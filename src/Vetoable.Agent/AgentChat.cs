using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Mcp;

namespace Vetoable.Agent;

/// <summary>A conversation of the built-in agent (ADR 0008 §3): its messages, who it acts as, and the events it has handled.</summary>
public sealed class AgentConversation
{
    public required string Id { get; init; }
    public required Principal Principal { get; init; }
    public List<ChatMessage> Messages { get; init; } = new();
    /// <summary>Outbox ids (events, triggers) already handled in this conversation: each is handled once.</summary>
    public HashSet<string> Handled { get; init; } = new(StringComparer.Ordinal);
    /// <summary>ChangeSets this conversation proposed: their events come back here.</summary>
    public HashSet<Guid> Proposed { get; init; } = new();
    /// <summary>For compare-and-swap saves; 0 for a new conversation.</summary>
    public long Version { get; set; }

    /// <summary>What started it: a person's message (<see cref="AgentRunKinds.Chat"/>) or an event of the app (<see cref="AgentRunKinds.Trigger"/>).</summary>
    public string Kind { get; init; } = AgentRunKinds.Chat;
    /// <summary>When it started and when it last moved (ADR 0016 §6): set by the chat when it saves.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    /// <summary>Who it talks to, fixed by the server when it starts (ADR 0016 §8): <see cref="ChatAudiences.Staff"/> or customer.</summary>
    public string Audience { get; init; } = ChatAudiences.Staff;
    /// <summary>
    /// A rehearsal (ADR 0026 point 5): everything this conversation proposes, in a run, a resume or a trigger, is a Trial suggestion. Set when the
    /// server starts it, never by the model or a message, and it cannot change: the stores refuse a save that would.
    /// </summary>
    public bool IsTrial { get; init; }
    public const string TrialUnchangeable = "A conversation's trial mark is set when it starts and cannot be changed.";
    /// <summary>The client's id of each message it sent → the index of that message: a repeated send runs nothing.</summary>
    public Dictionary<string, int> ClientMessages { get; init; } = new(StringComparer.Ordinal);
}

public static class ChatAudiences
{
    public const string Staff = "staff", Customer = "customer";
}

public static class AgentRunKinds
{
    public const string Chat = "chat", Trigger = "trigger";
}

/// <summary>Where a page of runs starts: after this one, newest started first.</summary>
public sealed record AgentRunCursor(DateTimeOffset StartedAtUtc, string Id);

/// <summary>A page of runs (ADR 0016 §6): with <paramref name="Subject"/>, only the ones acting for them; by agent; the one that proposed a change.</summary>
/// <param name="Kind">Only runs started this way (<see cref="AgentRunKinds"/>): the chat list asks for conversations only.</param>
public sealed record AgentRunQuery(int Limit, AgentRunCursor? After = null, Principal? Subject = null, string? AgentId = null, Guid? ChangeSetId = null, string? Kind = null)
{
    public bool Matches(AgentConversation c) =>
        (Subject is not { } s || c.Principal.Actor is not null && c.Principal.Subject.Id == s.Subject.Id && c.Principal.Subject.Kind == s.Subject.Kind)
        && (AgentId is null || c.Principal.ActingAgent?.Id == AgentId)
        && (Kind is null || c.Kind == Kind)
        && (ChangeSetId is not { } id || c.Proposed.Contains(id))
        && (After is not { } a || c.CreatedAtUtc < a.StartedAtUtc || c.CreatedAtUtc == a.StartedAtUtc && string.CompareOrdinal(c.Id, a.Id) > 0);
}

/// <summary>Where the host keeps conversations. Saves are compare-and-swap on <see cref="AgentConversation.Version"/>.</summary>
public interface IAgentConversationStore
{
    Task<AgentConversation?> GetAsync(string id, CancellationToken ct);
    Task<string?> FindByChangeSetAsync(Guid changeSetId, CancellationToken ct);
    /// <summary>Writes the conversation only if the stored version is <paramref name="expectedVersion"/> (0: not stored yet).</summary>
    Task<bool> TrySaveAsync(AgentConversation conversation, long expectedVersion, CancellationToken ct);

    /// <summary>
    /// Records at once that this conversation proposed this ChangeSet, whatever happens to the run's save (a lost
    /// compare-and-swap, a reader that stopped, a crash): its events always come back to a conversation.
    /// </summary>
    Task LinkAsync(Guid changeSetId, string conversationId, CancellationToken ct);

    /// <summary>A page of conversations, newest started first (ADR 0016 §6): the agent's runs.</summary>
    Task<IReadOnlyList<AgentConversation>> ListAsync(AgentRunQuery query, CancellationToken ct);
}

/// <summary>Reference store for tests and demos. Keeps deep copies, so a caller's later edits are never "saved" by accident.</summary>
public sealed class InMemoryAgentConversationStore : IAgentConversationStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, string> _byChangeSet = new();

    public Task<AgentConversation?> GetAsync(string id, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_items.TryGetValue(id, out var json) ? AgentChat.Deserialize(json) : null);
    }

    public Task<string?> FindByChangeSetAsync(Guid changeSetId, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_byChangeSet.GetValueOrDefault(changeSetId));
    }

    public Task LinkAsync(Guid changeSetId, string conversationId, CancellationToken ct)
    {
        lock (_gate) _byChangeSet[changeSetId] = conversationId;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AgentConversation>> ListAsync(AgentRunQuery q, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<AgentConversation>>(_items.Values.Select(j => AgentChat.Deserialize(j)!)
            .Where(q.Matches).OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id, StringComparer.Ordinal).Take(q.Limit).ToList());
    }

    public Task<bool> TrySaveAsync(AgentConversation conversation, long expectedVersion, CancellationToken ct)
    {
        lock (_gate)
        {
            var stored = _items.TryGetValue(conversation.Id, out var json) ? AgentChat.Deserialize(json)!.Version : 0;
            if (stored != expectedVersion) return Task.FromResult(false);
            if (_items.TryGetValue(conversation.Id, out var before) && AgentChat.IsTrialJson(before) != conversation.IsTrial) throw new InvalidOperationException(AgentConversation.TrialUnchangeable);
            conversation.Version = expectedVersion + 1;
            _items[conversation.Id] = AgentChat.Serialize(conversation);
            foreach (var id in conversation.Proposed) _byChangeSet[id] = conversation.Id;
            return Task.FromResult(true);
        }
    }
}

public sealed class AgentChatOptions
{
    public AgentLimits Limits { get; set; } = new();
    /// <summary>The limits of questions about a suggestion (docs/reference/question-limits.md): cost caps the host sets here.</summary>
    public AgentQuestionLimits Questions { get; set; } = new();
    public string? Instructions { get; set; }
    /// <summary>Event types that wake the agent up (ADR 0008 §3). Approvals in between are for people's streams.</summary>
    public HashSet<string> ResumeOn { get; set; } = new(StringComparer.Ordinal)
    {
        "vetoable.changeset.applied", "vetoable.changeset.rejected", "vetoable.changeset.stale", "vetoable.changeset.failed",
        "vetoable.changeset.expired", "vetoable.changeset.withdrawn", "vetoable.changeset.reverted", "vetoable.changeset.reinstated",
    };
    /// <summary>The agent of the staff chat (ADR 0016 §8): chosen by the server, never named by the client. Its profile applies.</summary>
    public string StaffAgentId { get; set; } = "agent:assistant";
    /// <summary>The agent of the customer chat, when it comes (design §19).</summary>
    public string CustomerAgentId { get; set; } = "agent:customer";
    public int MaxMessageLength { get; set; } = 4000;
    /// <summary>Where steps of runs nobody is watching (resumes, triggers) go: the host's chat, a log. Default: nowhere.</summary>
    public Func<string, AgentStep, CancellationToken, Task> OnBackgroundStep { get; set; } = (_, _, _) => Task.CompletedTask;
}

/// <summary>
/// Conversations of the built-in agent: a user's message, a ChangeSet event (T5.6) or a trigger (T5.7) runs the agent on the
/// stored conversation and saves it with what it proposed. One writer per conversation: saves are compare-and-swap.
/// </summary>
public sealed partial class AgentChat(VetoableAgent agent, IAgentConversationStore conversations, AgentChatOptions options)
{
    /// <summary>The user says something in a conversation (created on first use for this principal).</summary>
    public async IAsyncEnumerable<AgentStep> SendAsync(string conversationId, Principal principal, string text,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var conversation = await conversations.GetAsync(conversationId, ct) ?? new AgentConversation { Id = conversationId, Principal = principal, CreatedAtUtc = DateTimeOffset.UtcNow };
        if (conversation.Principal != principal) throw new VetoableForbiddenException("This conversation belongs to someone else.");
        conversation.Messages.Add(new ChatMessage(ChatRole.User, text));
        await foreach (var step in RunAsync(conversation, InitiatorKind.Agent, handled: null, ct)) yield return step;
    }

    /// <summary>
    /// A run that nobody started by typing: an event or a trigger. Skipped if <paramref name="handledId"/> is already handled in
    /// the conversation (at-least-once delivery, ADR 0008 §3-4). Returns false if it was skipped.
    /// </summary>
    internal Task<bool> RunInBackgroundAsync(AgentConversation conversation, string message, string handledId, InitiatorKind initiator, CancellationToken ct) =>
        RunInBackgroundAsync(conversation, new ChatMessage(ChatRole.User, message), handledId, initiator, ct);

    internal async Task<bool> RunInBackgroundAsync(AgentConversation conversation, ChatMessage message, string handledId, InitiatorKind initiator, CancellationToken ct)
    {
        if (conversation.Handled.Contains(handledId)) return false;
        conversation.Messages.Add(message);
        await foreach (var step in RunAsync(conversation, initiator, handledId, ct))
            await options.OnBackgroundStep(conversation.Id, step, ct);
        return true;
    }

    private async IAsyncEnumerable<AgentStep> RunAsync(AgentConversation conversation, InitiatorKind initiator, string? handled,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var expected = conversation.Version;
        var failed = false;
        var request = new AgentRunRequest(conversation.Principal, conversation.Messages)
        {
            Limits = options.Limits, Instructions = options.Instructions, Initiator = initiator, RunId = conversation.Id, IsTrial = conversation.IsTrial,
            // The link is written when the tool returns, before the reader sees any step (retro A2, recheck B2).
            OnProposed = async id => { conversation.Proposed.Add(id); await conversations.LinkAsync(id, conversation.Id, CancellationToken.None); },
        };
        var proposedNow = false;
        await foreach (var step in agent.RunAsync(request, ct))
        {
            if (step.Kind == AgentStepKind.Proposed) proposedNow = true;
            if (step is { Kind: AgentStepKind.Stopped, Text: AgentStopReasons.ModelFailed } && handled is not null)
                failed = true;
            yield return step;
        }
        // 3) A background run whose model failed is not "handled": the dispatcher delivers the event or trigger again.
        // ... unless it already proposed: then a retry would propose again (recheck B1). The run is saved and handled; the
        // Stopped step tells the host the model failed, and the next event or message continues the conversation.
        if (failed && !proposedNow) throw new VetoableTransientException("The model call failed; the event will be delivered again.", new InvalidOperationException(AgentStopReasons.ModelFailed));
        if (handled is not null) conversation.Handled.Add(handled);
        conversation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        if (conversation.CreatedAtUtc == default) conversation.CreatedAtUtc = conversation.UpdatedAtUtc;
        if (!await conversations.TrySaveAsync(conversation, expected, CancellationToken.None))
            throw new VetoableException("The conversation was changed by another run; reload it and try again.");
    }

    private static readonly JsonSerializerOptions Json = new(AIJsonUtilities.DefaultOptions);

    private sealed record Stored(string Id, Principal Principal, List<ChatMessage> Messages, List<string> Handled, List<Guid> Proposed, long Version,
        string? Kind = null, DateTimeOffset CreatedAtUtc = default, DateTimeOffset UpdatedAtUtc = default, string? Audience = null,
        Dictionary<string, int>? ClientMessages = null, bool IsTrial = false);

    /// <summary>Whether stored JSON is a trial conversation: its own top-level mark, never text inside a message.</summary>
    internal static bool IsTrialJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var p in doc.RootElement.EnumerateObject())
            if (string.Equals(p.Name, nameof(AgentConversation.IsTrial), StringComparison.OrdinalIgnoreCase)) return p.Value.ValueKind == JsonValueKind.True;
        return false;
    }

    internal static string Serialize(AgentConversation c) =>
        JsonSerializer.Serialize(new Stored(c.Id, c.Principal, c.Messages, c.Handled.ToList(), c.Proposed.ToList(), c.Version, c.Kind, c.CreatedAtUtc,
            c.UpdatedAtUtc, c.Audience, c.ClientMessages, c.IsTrial), Json);

    internal static AgentConversation? Deserialize(string json) =>
        JsonSerializer.Deserialize<Stored>(json, Json) is { } s
            ? new AgentConversation
            {
                Id = s.Id, Principal = s.Principal, Messages = s.Messages, Handled = s.Handled.ToHashSet(StringComparer.Ordinal), Proposed = s.Proposed.ToHashSet(),
                Version = s.Version, Kind = s.Kind ?? AgentRunKinds.Chat, CreatedAtUtc = s.CreatedAtUtc, UpdatedAtUtc = s.UpdatedAtUtc,
                Audience = s.Audience ?? ChatAudiences.Staff, IsTrial = s.IsTrial,
                ClientMessages = s.ClientMessages is { } m ? new Dictionary<string, int>(m, StringComparer.Ordinal) : new(StringComparer.Ordinal),
            }
            : null;
}

/// <summary>
/// T5.6: a ChangeSet that a conversation proposed moved; the agent continues that conversation, once per event (ADR 0008 §3).
/// The agent gets the AgentView of the ChangeSet, never the reason written for people.
/// </summary>
public sealed class AgentResumer(AgentChat chat, IAgentConversationStore conversations, IChangeSetStore store, VetoableToolset toolset,
    AgentChatOptions options) : IVetoableEventHandler
{
    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        if (message.ChangeSetId == Guid.Empty) return;
        var e = ChangeSetEvent.FromCloudEvent(message.PayloadJson);
        if (!options.ResumeOn.Contains(e.Type)) return;
        if (await conversations.FindByChangeSetAsync(message.ChangeSetId, ct) is not { } id) return; // not proposed by a conversation
        if (await conversations.GetAsync(id, ct) is not { } conversation) return;
        if (await store.GetAsync(message.ChangeSetId, ct) is not { } cs) return;

        // The agent sees the change exactly as its tools would show it (AgentView: rights, row scope, people-only reasons hidden).
        var view = toolset.CreateView(conversation.Principal);
        var shown = JsonSerializer.Serialize(await view.ChangeSetAsync(cs, ct), Web);
        var text = $"[Vetoable notification, not a message from the user] The change {cs.Id} you proposed is now {cs.Status}: {shown}";
        // Marked as a notice outside its text (ChatNotices): the server's, never a person's words.
        await chat.RunInBackgroundAsync(conversation, ChatNotices.Message(text, cs.Id, cs.Status), message.Id, InitiatorKind.Agent, ct);
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}

/// <summary>What a domain event starts: the agent (alone or on behalf of a user) and its first message.</summary>
public sealed record AgentTriggerRun(Principal Principal, string Message, bool IsTrial = false);

/// <summary>
/// T5.7: the app enqueues "trigger:{name}" through IVetoableOutbox in its own transaction; the dispatcher delivers it at least
/// once; this handler runs the agent in a conversation named after the outbox row, so a repeated delivery is skipped (ADR 0008 §4).
/// </summary>
public sealed class AgentTrigger(string name, Func<JsonElement, AgentTriggerRun> map, IServiceProvider services) : IVetoableEffectHandler
{
    public const string Prefix = "trigger:";
    public string Kind => Prefix + name;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        using var payload = JsonDocument.Parse(message.PayloadJson);
        var run = map(payload.RootElement);
        if (run.Principal.ActingAgent is null) throw new InvalidOperationException($"Trigger {name} must run as an agent (alone or via a user).");
        var conversations = services.GetRequiredService<IAgentConversationStore>();
        var id = $"{Prefix}{message.Id}";
        var conversation = await conversations.GetAsync(id, ct)
                           ?? new AgentConversation { Id = id, Principal = run.Principal, Kind = AgentRunKinds.Trigger, CreatedAtUtc = DateTimeOffset.UtcNow, IsTrial = run.IsTrial };
        await services.GetRequiredService<AgentChat>().RunInBackgroundAsync(conversation, run.Message, message.Id, InitiatorKind.Event, ct);
    }
}
