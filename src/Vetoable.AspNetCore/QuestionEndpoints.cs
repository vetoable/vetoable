using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;

namespace Vetoable.AspNetCore;

/// <summary>
/// Questions about a suggestion (ADR 0023): a person who may see it asks the assistant in the card; it answers in a read-only
/// explain mode with the asker's rights. Questions never change the suggestion. Staff only; the feature exists only with the
/// built-in agent and a chat client.
/// </summary>
public static class QuestionEndpoints
{
    public const string DefaultPattern = "/vetoable/changesets/{id:guid}/questions";
    public const int MaxText = 1000;

    public static RouteGroupBuilder MapVetoableQuestions(this IEndpointRouteBuilder app, string pattern = DefaultPattern, Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? ChangeSetEventStream.Person; // a person of the company: customers and agents are 401
        var g = app.MapGroup(pattern).WithMetadata(new VetoableFeature(VetoableFeature.Ask));
        VetoableStaff.WarnIfOpen(app);
        if (app.ServiceProvider.GetService<QuestionGate>() is { } gate) gate.Mapped = true;

        g.MapGet("", (HttpContext http, Guid id, string? cursor, int? limit) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (VetoableEndpoint.Limit(limit) is not { } size) return VetoableEndpoint.BadRequest(http, "limit must be 1 to 100.");
            var after = cursor is null ? 0 : Decode(cursor);
            if (after is null) return VetoableEndpoint.BadRequest(http, "cursor is not one this server gave.");
            if (await VisibleAsync(sp, me, id, ct) is not { } cs) return NotFound(http);
            var page = await Store(sp).ListAsync(cs.Id, after.Value, size, ct);
            var secret = await SecretAsync(sp, cs, ct);
            var names = new PeopleNames(sp);
            var turns = new List<QuestionTurn>();
            foreach (var q in page) turns.Add(await QuestionViews.TurnAsync(sp, me, q, secret, names, ct, cs));
            return VetoableHttp.Json(new QuestionPage(turns, page.Count == size ? Encode(page[^1].Seq) : null));
        })).Answers<QuestionPage>(200, 400, 401, 403, 404);

        g.MapPost("", (HttpContext http, Guid id, QuestionRequest body) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (body.Id is not { } qid || qid == Guid.Empty) return VetoableEndpoint.BadRequest(http, "id is needed: a uuid the client makes.");
            if (body.Text?.Trim() is not { Length: > 0 and <= MaxText } text) return VetoableEndpoint.BadRequest(http, $"text is needed, 1 to {MaxText} characters.");
            if (await VisibleAsync(sp, me, id, ct) is not { } cs) return NotFound(http);
            var store = Store(sp);
            var gate = sp.GetRequiredService<QuestionGate>();
            Question asked;
            try
            {
                // The same id again is the same turn, whatever happened since (a double click, a retry after a decision).
                if (await store.GetAsync(qid, ct) is { } again)
                    return again.ChangeSetId == cs.Id && again.AskedBy == me.Id ? await TurnAsync(sp, me, cs, again, ct)
                        : VetoableEndpoint.BadRequest(http, "This id belongs to another question: make a new one.");
                if (cs.Status != ChangeSetStatus.Pending)
                    return VetoableEndpoint.Problem(http, StatusCodes.Status409Conflict, "This suggestion is decided: questions are closed. The thread stays readable.");
                var counts = await store.CountsAsync([cs.Id], ct);
                if (counts[cs.Id].Values.Sum() >= gate.Limits.MaxPerSuggestion)
                    return Limited(http, $"This suggestion has {gate.Limits.MaxPerSuggestion} questions already; no more can be asked.");
                if (gate.TryCount(me.Id) is { } refusal) return Limited(http, refusal);
                var audit = new AuditDraft(cs.Id, QuestionAudit.Asked, me.Id, sp.GetRequiredService<IVetoableClock>().UtcNow, AuditPayload.Question(qid));
                var question = new Question { Id = qid, ChangeSetId = cs.Id, AskedBy = me.Id, AskedAtUtc = audit.AtUtc, StatusAtAsk = cs.Status, Text = text };
                (asked, var inserted) = await store.AskAsync(question, audit, ct);
                if (!inserted) return await TurnAsync(sp, me, cs, asked, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not VetoableException)
            {
                return VetoableEndpoint.Problem(http, StatusCodes.Status503ServiceUnavailable, "The assistant is unavailable: nothing was stored. Ask again later.");
            }

            var kept = false;
            {
                var options = sp.GetRequiredService<AgentChatOptions>();
                // Nothing sensitive reaches the model (ADR 0023): the context and the question through the agent's mask.
                var secret = await SecretAsync(sp, cs, ct);
                var (context, words) = await QuestionViews.ContextAsync(sp, me, cs, secret, ct);
                var result = await sp.GetRequiredService<ExplainAgent>().AnswerAsync(
                    new ExplainRequest(me, options.StaffAgentId, context, PersonCard.Mask(text, secret)), ct);
                var answered = asked with
                {
                    // For a business user: an internal identifier the model echoed reads as the card shows it, or goes.
                    AnswerText = result.Text is { } said ? words.Scrub(said) is { Length: > 0 } clean ? clean : said : null,
                    // The model's own words, kept for auditors and admins only (QuestionViews.TurnAsync).
                    AnswerModelText = result.Text,
                    AnswerError = result.Error, Model = result.Model, Steps = result.Steps, Reads = result.Reads, Facts = result.Facts,
                };
                // With an Answered entry in the chain: the stream says "question" again, so other viewers refresh (no text).
                var landed = new AuditDraft(cs.Id, QuestionAudit.Answered, me.Id, sp.GetRequiredService<IVetoableClock>().UtcNow, AuditPayload.Question(asked.Id));
                try { if (kept = await store.AnswerAsync(answered, landed, ct)) asked = answered; }
                catch (Exception ex) when (ex is not OperationCanceledException) { } // not saved: interrupted; ask again
            }
            return await TurnAsync(sp, me, cs, asked, ct, interrupted: !kept && !asked.Answered);
        })).Answers<QuestionTurn>(200, 400, 401, 403, 404, 409, 429, 503);
        return g;
    }

    private static IResult Limited(HttpContext http, string detail) =>
        VetoableHttp.Problem(http, StatusCodes.Status429TooManyRequests, VetoableProblemCodes.RateLimited, detail);

    private static IQuestionStore Store(IServiceProvider sp) => sp.GetRequiredService<IQuestionStore>();

    /// <summary>The change, when this person may see it: else null, answered like a missing one (no existence leak).</summary>
    private static async Task<ChangeSet?> VisibleAsync(IServiceProvider sp, Principal me, Guid id, CancellationToken ct) =>
        await sp.GetRequiredService<IChangeSetStore>().GetAsync(id, ct) is { } cs
        && await PeopleView.MaySeeAsync(sp.GetRequiredService<IVetoableAuthorizer>(), me, cs, ct, sp.GetRequiredService<ChangeSetService>()) ? cs : null;

    private static async Task<IReadOnlyCollection<string>> SecretAsync(IServiceProvider sp, ChangeSet cs, CancellationToken ct) =>
        sp.GetService<ISensitiveValues>() is { } sensitive ? await sensitive.OfAsync(cs, ct) : [];

    private static async Task<IResult> TurnAsync(IServiceProvider sp, Principal me, ChangeSet cs, Question q, CancellationToken ct, bool interrupted = false)
    {
        var turn = await QuestionViews.TurnAsync(sp, me, q, await SecretAsync(sp, cs, ct), new PeopleNames(sp), ct, cs);
        // This request knows its answer was not kept: say interrupted now, not answering until the time limit passes.
        return VetoableHttp.Json(interrupted ? turn with { AnswerState = QuestionStates.Interrupted } : turn);
    }

    private static IResult NotFound(HttpContext http) =>
        VetoableHttp.Problem(http, StatusCodes.Status404NotFound, VetoableProblemCodes.NotFound, "There is no such suggestion, or you may not see it.");

    private static string Encode(int seq) => Base64Url.EncodeToString(Encoding.ASCII.GetBytes("q" + seq.ToString(CultureInfo.InvariantCulture)));

    private static int? Decode(string cursor)
    {
        try
        {
            var text = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(cursor));
            return text.StartsWith('q') && int.TryParse(text[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        }
        catch (FormatException) { return null; }
    }
}
