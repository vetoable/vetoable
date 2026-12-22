using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore;

/// <summary>A decision as people see it.</summary>
public sealed record DecisionView(string ApproverId, string Decision, DateTimeOffset AtUtc, string? Reason)
{
    /// <summary>The approver by name ("Priya"), else the id (ADR 0016 §11).</summary>
    public string ApproverName { get; init; } = ApproverId;
    /// <summary>Questions this decider asked about the change: "Nora approved · asked 2 questions" (ADR 0023).</summary>
    public int AskedQuestions { get; init; }
    /// <summary>The author decided on their own suggestion through the development switch (ADR 0029 §7): the card says so.</summary>
    public bool SelfApprovalInDevelopment { get; init; }
}

/// <summary>A ChangeSet as a person sees it (ADR 0010): the diff of entities they may read, every reason, what they may do now.</summary>
public sealed record PersonChangeSet(
    Guid Id, string Action, string Status, string Author, string Initiator, int RequiredApprovals, int Approvals,
    IReadOnlyList<DecisionView> Decisions, string? Reason, IReadOnlyList<PersonEntityChange> Changes, bool HasChangesYouCannotSee,
    IReadOnlyList<PersonEffect> Effects, Guid? RevertOf, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc,
    bool CanApprove, bool CanWithdraw, bool CanApply, bool CanRevert, long Version)
{
    /// <summary>The action in people's words ("Refund"); never its code name (ADR 0016 §5).</summary>
    public string ActionLabel { get; init; } = "";
    /// <summary>The person who asked, by name ("Sam"), else the id; <see cref="AuthorAgent"/> the agent that asked for them.</summary>
    public string AuthorName { get; init; } = "";
    public string? AuthorAgent { get; init; }
    /// <summary>The agent's id ("agent:assistant"); <see cref="AuthorAgent"/> is its display name (ADR 0016 §18).</summary>
    public string? AuthorAgentId { get; init; }
    /// <summary>The whole change in one line ("Refund $86.40 · Order 10249").</summary>
    public string Title { get; init; } = "";
    /// <summary>What tells it from a similar change (its free-text argument); null when it has none or touches rows you may not see.</summary>
    public string? Summary { get; init; }
    public ServerText WhyYou { get; init; } = new("policy", new Dictionary<string, string>(), "");
    /// <summary>On the change's own answer: pending and its data moved since it was proposed. Null in lists.</summary>
    public bool? OutOfDate { get; init; }

    /// <summary>True only when a take-back would really be proposed now (ADR 0016 §18); <see cref="NoTakeBack"/> says why not.</summary>
    public bool CanTakeBack { get; init; }

    /// <summary>"Effects will not be sent: background delivery is off." on a change with effects nobody delivers (ADR 0021 §3).</summary>
    public string? DeliveryNote { get; init; }

    /// <summary>What the system decided and why, never a person's reason (ADR 0016 §19); null for a rejection.</summary>
    public ServerText? StatusReason { get; init; }
    public ServerText? NoTakeBack { get; init; }
    /// <summary>The added instructions the assistant's run used (ADR 0026): source, id and version, never the text.</summary>
    public IReadOnlyList<InstructionRefView> Instructions { get; init; } = [];
    /// <summary>A trial suggestion (ADR 0026 §5.4): made to try, left out of the review record, marked in every window.</summary>
    public bool IsTrial { get; init; }
    /// <summary>"Trial: nothing will be applied" on a trial suggestion; null otherwise.</summary>
    public ServerText? TrialNote { get; init; }
    /// <summary>On the change's own answer, while it waits: who may still approve it, by name - only when the approvers are the
    /// Vetoable:Approvers list; null with a custom authorizer and in lists (ADR 0022).</summary>
    public IReadOnlyList<string>? ApproverNames { get; init; }
    /// <summary>This person may ask the assistant about it now (ADR 0023): the feature on, waiting, under the limits.</summary>
    public bool CanAsk { get; init; }
    /// <summary>Questions asked about it so far, by anyone (ADR 0023).</summary>
    public int QuestionCount { get; init; }
    /// <summary>This person's approval is the last one needed and applies the change at once: "Approving applies it now" (ADR 0022).</summary>
    public bool AppliesOnApprove { get; init; }
    /// <summary>On the change's own answer: the agent's run that proposed it, when this person may see that run (ADR 0016 §6).</summary>
    public string? RunId { get; init; }
    /// <summary>
    /// On the change's own answer, for a change an agent proposed: a summary of the agent's work behind it, names only (ADR 0016 §6). Not the
    /// suggestion's stored origin (its trial mark and instructions, <see cref="IsTrial"/> and <see cref="Instructions"/>): ADR 0029 §11.
    /// </summary>
    public AgentWork? AgentWork { get; init; }

    /// <summary>
    /// Other pending changes by the same author with the same diff (ADR 0020 §4), oldest first, only those this person may
    /// see: approving more than one applies it more than once. Empty when there are none or this one is not pending.
    /// </summary>
    public IReadOnlyList<SamePendingRef> SamePending { get; init; } = [];

    /// <summary>The warning about <see cref="SamePending"/> in people's words; null when there is none.</summary>
    public ServerText? SamePendingText { get; init; }
}

/// <summary>A pending twin of a change: the same author and the same diff (ADR 0020 §4).</summary>
public sealed record SamePendingRef(Guid Id, DateTimeOffset CreatedAtUtc);

/// <summary>A safe summary of the agent's work behind a change: never values or record keys.</summary>
public sealed record AgentWork(string StartedBy, DateTimeOffset? StartedAtUtc, int? Steps, IReadOnlyList<string> Tools, IReadOnlyList<string> EntitiesRead, bool Refused);

public sealed record InstructionRefView(string Source, string Id, int Version);

/// <param name="Trial">Make it a trial suggestion; needs the named right <c>trial.create</c> (ADR 0026 §5.4).</param>
internal sealed record ProposeRequest(string Action, JsonElement Arguments, bool? Trial = null);
// Internal: Microsoft.Extensions.AI 11.1 has a public DecisionRequest, and a host that imports both namespaces must not meet an ambiguous name.
internal sealed record DecisionRequest(string? Reason);

/// <summary>
/// The approvals API for people (sprint 3, T7.1, T7.3, ADR 0010). Agents never use it: an agent token gets 401. Every operation
/// goes through ChangeSetService, so the rules are the same as in-process: maker-checker, rights re-read, CAS.
/// </summary>
public static class ChangeSetEndpoints
{
    public const string DefaultPrefix = "/vetoable/changesets";

    /// <summary>The named right to make a trial suggestion (ADR 0026 §5.4): false for everyone until the host says who.</summary>
    public const string TrialRight = "trial.create";

    private static readonly int[] DecisionProblems = [400, 401, 403, 404, 409, 422, 503];
    private const int Stale = StatusCodes.Status412PreconditionFailed;

    public static RouteGroupBuilder MapVetoableChangeSets(this IEndpointRouteBuilder app, string prefix = DefaultPrefix,
        Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? ChangeSetEventStream.Person;
        var g = app.MapGroup(prefix).WithMetadata(new VetoableFeature(VetoableFeature.Changes));
        VetoableStaff.WarnIfOpen(app);
        ChangeSetList.WarnIfCursorsCannotBeSealed(app.ServiceProvider);

        g.MapGet("", (HttpContext http, string? view, string? status, string? cursor, int? limit, string? record) => Run(http, who, (me, sp, ct) =>
            ChangeSetList.PageAsync(http, me, sp, view, status, cursor, limit, record, detail => Problem(http, StatusCodes.Status400BadRequest, detail), ct)))
            .Answers<ChangeSetPage>(200, 400, 401, 403);

        g.MapGet("{id:guid}", (HttpContext http, Guid id) => Run(http, who, async (me, sp, ct) =>
            await sp.GetRequiredService<IChangeSetStore>().GetAsync(id, ct) is { } cs && await PeopleView.MaySeeAsync(Auth(sp), me, cs, ct, Service(sp))
                ? Shown(http, await PeopleView.ShowAsync(sp, me, cs, readNow: true, ct))
                : VetoableHttp.NotFound(http))).Answers<PersonChangeSet>(200, 401, 403, 404);

        // T7.3: a person proposes a change through the same path as an agent (maker-checker: they cannot approve it themselves).
        g.MapPost("", (HttpContext http, ProposeRequest body) => Run(http, who, async (me, sp, ct) =>
        {
            if (body.Arguments.ValueKind != JsonValueKind.Object) return Problem(http, StatusCodes.Status400BadRequest, "Arguments must be a JSON object.");
            var call = sp.GetRequiredService<ActionRegistry>().CallJson(body.Action, body.Arguments.GetRawText());
            if (call.ActionName == RevertAction.Name) throw new VetoableForbiddenException("Take a change back with /revert.");
            var trial = body.Trial == true;
            if (trial && !await Auth(sp).CanAsync(me, TrialRight, null, ct)) throw new VetoableForbiddenException($"Making a trial suggestion needs the right {TrialRight}.");
            var cs = await Service(sp).ProposeAsync(call, me, InitiatorKind.Human, ct, options: trial ? new ProposeOptions { IsTrial = true } : null);
            http.Response.Headers.Location = $"{prefix}/{cs.Id}";
            return VetoableHttp.Json(await PeopleView.ShowAsync(sp, me, cs, readNow: true, ct), StatusCodes.Status201Created);
        })).Answers<PersonChangeSet>(201, 400, 401, 403, 422, 503);

        g.MapPost("{id:guid}/approve", (HttpContext http, Guid id, DecisionRequest? body) =>
            Act(http, who, id, (s, me, v, ct) => s.ApproveAsync(id, me, body?.Reason, ct, v))).Decision();
        g.MapPost("{id:guid}/reject", (HttpContext http, Guid id, DecisionRequest body) =>
            Act(http, who, id, (s, me, v, ct) => s.RejectAsync(id, me, body.Reason ?? "", ct, v))).Decision();
        g.MapPost("{id:guid}/withdraw", (HttpContext http, Guid id) =>
            Act(http, who, id, (s, me, v, ct) => s.WithdrawAsync(id, me, ct, v))).Decision();
        g.MapPost("{id:guid}/apply", (HttpContext http, Guid id) =>
            Act(http, who, id, (s, me, v, ct) => s.ApplyAsync(id, me, ct, v))).Decision();
        g.MapPost("{id:guid}/revert", (HttpContext http, Guid id) =>
            Act(http, who, id, (s, me, v, ct) => s.ProposeRevertAsync(id, me, ct, v))).Decision();
        return g;
    }

    private static ChangeSetService Service(IServiceProvider sp) => sp.GetRequiredService<ChangeSetService>();
    private static IVetoableAuthorizer Auth(IServiceProvider sp) => sp.GetRequiredService<IVetoableAuthorizer>();

    private static RouteHandlerBuilder Decision(this RouteHandlerBuilder b) =>
        b.Answers<PersonChangeSet>(200, DecisionProblems).Produces<VersionMismatchProblem>(Stale, VetoableHttp.ProblemContentType);

    /// <summary>The change as the person sees it, with its version as the ETag (ADR 0015 §5).</summary>
    private static IResult Shown(HttpContext http, PersonChangeSet shown)
    {
        http.Response.Headers.ETag = VetoableETag.For(shown.Version);
        return VetoableHttp.Json(shown);
    }

    /// <summary>
    /// An operation on a ChangeSet the person may see; anything else answers like a missing one. If-Match goes to the service,
    /// which compares it with the version it writes on (CAS): another version is 412 with the change as it is now.
    /// </summary>
    private static Task<IResult> Act(HttpContext http, Func<HttpContext, Principal?> who, Guid id,
        Func<ChangeSetService, Principal, long?, CancellationToken, Task<ChangeSet>> op) =>
        Run(http, who, async (me, sp, ct) =>
        {
            if (!VetoableETag.TryReadIfMatch(http.Request, out var expected))
                return Problem(http, StatusCodes.Status400BadRequest, "If-Match must be \"v{version}\" (the ETag you got) or *.");
            if (await Visible(sp, me, id, ct) is null) return VetoableHttp.NotFound(http);
            try { return Shown(http, await PeopleView.ShowAsync(sp, me, await op(Service(sp), me, expected, ct), readNow: true, ct)); }
            catch (VersionMismatchException)
            {
                return await Visible(sp, me, id, ct) is { } now
                    ? VetoableHttp.VersionMismatch(http, await PeopleView.ShowAsync(sp, me, now, readNow: true, ct))
                    : VetoableHttp.NotFound(http);
            }
        });

    private static async Task<ChangeSet?> Visible(IServiceProvider sp, Principal me, Guid id, CancellationToken ct) =>
        await sp.GetRequiredService<IChangeSetStore>().GetAsync(id, ct) is { } cs && await PeopleView.MaySeeAsync(Auth(sp), me, cs, ct, Service(sp)) ? cs : null;

    private static Task<IResult> Run(HttpContext http, Func<HttpContext, Principal?> who,
        Func<Principal, IServiceProvider, CancellationToken, Task<IResult>> body) => VetoableEndpoint.Run(http, who, body);

    private static IResult Problem(HttpContext http, int status, string detail) => VetoableEndpoint.Problem(http, status, detail);
}
