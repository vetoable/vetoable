using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.Extensions.AI;

namespace Vetoable.Agent;

/// <summary>Limits of the chat (design §19): per person, conversation and audience. The staff default allows everything.</summary>
public interface IVetoableChatLimiter
{
    ValueTask<bool> AllowAsync(Principal person, string conversationId, string audience, CancellationToken ct);
}

internal sealed class NoChatLimits : IVetoableChatLimiter
{
    public ValueTask<bool> AllowAsync(Principal person, string conversationId, string audience, CancellationToken ct) => ValueTask.FromResult(true);
}

/// <summary>The chat refused a message by its limits (429 rate-limited).</summary>
public sealed class ChatLimitException(string message) : VetoableException(message);

/// <summary>Another message changed the conversation at the same moment (409).</summary>
public sealed class ChatConflictException(string message) : VetoableException(message);

/// <summary>The staff and customer chat (ADR 0016 §8): conversations the server starts and binds to a person.</summary>
public sealed partial class AgentChat
{
    /// <summary>
    /// Starts a conversation for this person. The audience comes from who the person is (staff: a person of the company;
    /// customer: a customer); the agent and its profile from the audience. The id is random and bound to the person.
    /// <paramref name="trial"/>: a rehearsal (ADR 0026 point 5): everything it proposes is a Trial suggestion; the mark never changes.
    /// </summary>
    public async Task<AgentConversation> StartAsync(Principal person, string audience, AgentProfiles profiles, CancellationToken ct, bool trial = false)
    {
        var kind = audience == ChatAudiences.Staff ? PrincipalKind.Human : PrincipalKind.Customer;
        if (person.Kind != kind || person.Actor is not null) throw new VetoableForbiddenException($"This chat is not for a {person.Kind.ToString().ToLowerInvariant()}.");
        var agentId = audience == ChatAudiences.Staff ? options.StaffAgentId : options.CustomerAgentId;
        if (profiles.Find(agentId) is null)
            throw new VetoableTransientException($"The chat's agent {agentId} has no profile: the host has not set it up.", new InvalidOperationException(agentId));
        var now = DateTimeOffset.UtcNow;
        var c = new AgentConversation
        {
            Id = "c_" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)), Principal = person.Via(Principal.Agent(agentId)),
            Audience = audience, Kind = AgentRunKinds.Chat, CreatedAtUtc = now, UpdatedAtUtc = now, IsTrial = trial,
        };
        if (!await conversations.TrySaveAsync(c, 0, ct)) throw new VetoableException("Could not start the conversation; try again.");
        return c;
    }

    /// <summary>The conversation, only for the person it belongs to (anyone else: null, like a missing one).</summary>
    public async Task<AgentConversation?> OwnAsync(string id, Principal person, string audience, CancellationToken ct) =>
        await conversations.GetAsync(id, ct) is { } c && c.Audience == audience && c.Principal.Actor is not null
        && c.Principal.Subject.Id == person.Id && c.Principal.Subject.Kind == person.Kind ? c : null;

    /// <summary>
    /// Sends a message once per <paramref name="clientMessageId"/>: the first send runs the agent, a repeat answers the same
    /// conversation and runs nothing. Returns the conversation and where this message starts in it.
    /// </summary>
    public async Task<(AgentConversation Conversation, int From)> SendOnceAsync(AgentConversation c, string clientMessageId, string text,
        IVetoableChatLimiter limiter, CancellationToken ct)
    {
        if (c.ClientMessages.TryGetValue(clientMessageId, out var seen)) return (c, seen);
        if (text.Length == 0 || text.Length > options.MaxMessageLength) throw new ArgumentException($"A message is 1 to {options.MaxMessageLength} characters.");
        if (!await limiter.AllowAsync(c.Principal.Subject, c.Id, c.Audience, ct)) throw new ChatLimitException("Too many messages for now; try again later.");
        var from = c.Messages.Count;
        c.ClientMessages[clientMessageId] = from;
        c.Messages.Add(new ChatMessage(ChatRole.User, text) { CreatedAt = DateTimeOffset.UtcNow });
        try { await foreach (var _ in RunAsync(c, InitiatorKind.Agent, handled: null, ct)) { } }
        catch (VetoableException) // the save lost its compare-and-swap
        {
            // The same message sent twice at once: the other send ran it, and this one answers what it saved.
            if (await conversations.GetAsync(c.Id, ct) is { } now && now.ClientMessages.TryGetValue(clientMessageId, out var other)) return (now, other);
            throw new ChatConflictException("The conversation moved on while this message ran; read it again and send once more.");
        }
        return (c, from);
    }
}
