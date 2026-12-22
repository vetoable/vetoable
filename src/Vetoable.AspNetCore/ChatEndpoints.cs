using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;

namespace Vetoable.AspNetCore;

internal sealed record Conversation(string Id, string Audience, string Agent, DateTimeOffset CreatedAtUtc)
{
    /// <summary>A rehearsal: everything proposed in it is a Trial suggestion. Set when it started; never changes.</summary>
    public bool IsTrial { get; init; }
}
internal sealed record SendMessageRequest(string? ClientMessageId, string? Text);
/// <param name="Trial">A rehearsal: everything the assistant proposes in it is a Trial suggestion. Needs the named right <c>trial.create</c>.</param>
internal sealed record StartConversationRequest(bool? Trial = null);
internal sealed record ChatTurn(IReadOnlyList<ChatMessageView> Messages);
internal sealed record ChatMessagePage(IReadOnlyList<ChatMessageView> Items, string? Next);
internal sealed record ConversationSummary(string Id, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, string Title);
internal sealed record ConversationPage(IReadOnlyList<ConversationSummary> Items, string? Next);

/// <summary>
/// The staff chat with the built-in agent (ADR 0016 §8, design §19): the server starts a conversation for the person signed in,
/// with the staff agent; messages are typed parts for staff. Customers are refused here: their entry is a separate one.
/// </summary>
public static class ChatEndpoints
{
    public const string DefaultPrefix = "/vetoable/agents/chat";
    public const int MaxClientMessageId = 100;

    public static RouteGroupBuilder MapVetoableAgentChat(this IEndpointRouteBuilder app, string prefix = DefaultPrefix, Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? ChangeSetEventStream.Person; // a person of the company: a customer or an agent is refused (401)
        var g = app.MapGroup(prefix).WithMetadata(new VetoableFeature(VetoableFeature.Chat));
        VetoableStaff.WarnIfOpen(app);

        g.MapPost("conversations", (HttpContext http, StartConversationRequest? body, CancellationToken _) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            // A rehearsal (ADR 0026 point 5) needs the named right, as a trial suggestion does; the mark is the server's from here on.
            var trial = body?.Trial == true;
            if (trial && !await sp.GetRequiredService<IVetoableAuthorizer>().CanAsync(me, ChangeSetEndpoints.TrialRight, null, ct))
                throw new VetoableForbiddenException($"Starting a trial conversation needs the right {ChangeSetEndpoints.TrialRight}.");
            var c = await Chat(sp).StartAsync(me, ChatAudiences.Staff, sp.GetRequiredService<AgentProfiles>(), ct, trial);
            http.Response.Headers.Location = $"{prefix}/conversations/{c.Id}/messages";
            return VetoableHttp.Json(View(c), StatusCodes.Status201Created);
        })).Answers<Conversation>(201, 401, 403, 503);

        // My conversations, newest first (ADR 0016 §22): only the signed-in person's own, whoever asks - an operator included.
        g.MapGet("conversations", (HttpContext http, string? cursor, int? limit) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (VetoableEndpoint.Limit(limit) is not { } size) return VetoableEndpoint.BadRequest(http, "limit must be 1 to 100.");
            AgentRunCursor? after = null;
            if (cursor is not null && (after = AgentRunEndpoints.DecodeRun(cursor)) is null) return VetoableEndpoint.BadRequest(http, "cursor is not one this server gave.");
            // Filtered in the query, so a page is never short: conversations only (no trigger runs); a person's own, and a person
            // (PrincipalKind.Human) only ever has staff conversations - a customer's are under a Customer subject (ChatConversations).
            var page = await sp.GetRequiredService<IAgentConversationStore>().ListAsync(new AgentRunQuery(size, after, me, Kind: AgentRunKinds.Chat), ct);
            return VetoableHttp.Json(new ConversationPage(page.Select(Summary).ToList(),
                page.Count == size ? AgentRunEndpoints.EncodeRun(new AgentRunCursor(page[^1].CreatedAtUtc, page[^1].Id)) : null));
        })).Answers<ConversationPage>(200, 400, 401, 403);

        g.MapPost("conversations/{id}/messages", (HttpContext http, string id, SendMessageRequest body) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (body.ClientMessageId is not { Length: > 0 and <= MaxClientMessageId } cid)
                return VetoableEndpoint.BadRequest(http, $"clientMessageId is needed, 1 to {MaxClientMessageId} characters.");
            if (body.Text is null) return VetoableEndpoint.BadRequest(http, "text is needed.");
            if (await Chat(sp).OwnAsync(id, me, ChatAudiences.Staff, ct) is not { } c) return NotFound(http);
            try
            {
                var (after, from) = await Chat(sp).SendOnceAsync(c, cid, body.Text, sp.GetRequiredService<IVetoableChatLimiter>(), ct);
                var turn = (await StaffViewAsync(sp, after, ct)).Where(m => int.Parse(m.Id, CultureInfo.InvariantCulture) >= from)
                    .TakeWhile((m, i) => i == 0 || m.ClientMessageId is null).ToList(); // this message and the answer, up to the next send
                return VetoableHttp.Json(new ChatTurn(turn));
            }
            catch (ChatLimitException ex) { return VetoableHttp.Problem(http, StatusCodes.Status429TooManyRequests, VetoableProblemCodes.RateLimited, ex.Message); }
            catch (ChatConflictException ex) { return VetoableEndpoint.Problem(http, StatusCodes.Status409Conflict, ex.Message); }
        })).Answers<ChatTurn>(200, 400, 401, 403, 404, 409, 429, 503);

        g.MapGet("conversations/{id}/messages", (HttpContext http, string id, string? cursor, int? limit) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (VetoableEndpoint.Limit(limit) is not { } size) return VetoableEndpoint.BadRequest(http, "limit must be 1 to 100.");
            var from = cursor is null ? 0 : Decode(cursor);
            if (from is null) return VetoableEndpoint.BadRequest(http, "cursor is not one this server gave.");
            if (await Chat(sp).OwnAsync(id, me, ChatAudiences.Staff, ct) is not { } c) return NotFound(http);
            var all = await StaffViewAsync(sp, c, ct);
            var page = all.Skip(from.Value).Take(size).ToList();
            return VetoableHttp.Json(new ChatMessagePage(page, from.Value + size < all.Count ? Encode(from.Value + size) : null));
        })).Answers<ChatMessagePage>(200, 400, 401, 403, 404);
        return g;
    }

    /// <summary>The conversation as its person reads it: a refused call's words through the value safety net (ChatRefusals).</summary>
    private static async Task<IReadOnlyList<ChatMessageView>> StaffViewAsync(IServiceProvider sp, AgentConversation c, CancellationToken ct) =>
        await ChatRefusals.MaskAsync(sp, c, ChatProjection.For(c, ChatAudiences.Staff), ct);

    private static AgentChat Chat(IServiceProvider sp) => sp.GetRequiredService<AgentChat>();

    public const int TitleLength = 80;

    private static ConversationSummary Summary(AgentConversation c)
    {
        var first = ChatProjection.For(c, ChatAudiences.Staff).Where(m => m.Role == "me")
            .SelectMany(m => m.Parts).FirstOrDefault(p => p.Kind == ChatPart.TextKind)?.Text?.Trim() ?? "";
        return new(c.Id, c.CreatedAtUtc, c.UpdatedAtUtc, first.Length <= TitleLength ? first : first[..(TitleLength - 1)].TrimEnd() + "…");
    }

    private static Conversation View(AgentConversation c) => new(c.Id, c.Audience, c.Principal.ActingAgent!.Id, c.CreatedAtUtc) { IsTrial = c.IsTrial };

    private static IResult NotFound(HttpContext http) =>
        VetoableHttp.Problem(http, StatusCodes.Status404NotFound, VetoableProblemCodes.NotFound, "There is no such conversation, or it is not yours.");

    private static string Encode(int index) => Base64Url.EncodeToString(Encoding.ASCII.GetBytes("m" + index.ToString(CultureInfo.InvariantCulture)));

    private static int? Decode(string cursor)
    {
        try
        {
            var text = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(cursor));
            return text.StartsWith('m') && int.TryParse(text[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : null;
        }
        catch (FormatException) { return null; }
    }
}
