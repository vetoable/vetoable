using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore;

/// <summary>A rejection's reason, newest first: only for a suggestion this person may see (ADR 0024 rule 7).</summary>
internal sealed record ReviewRecordReason(Guid ChangeSetId, DateTimeOffset AtUtc, string Reason, string By, string Title);

/// <summary>What people decided about one agent's suggestions of one action in the window (ADR 0024 §1).</summary>
internal sealed record ReviewRecordRow(string Agent, string AgentName, string Action, string ActionLabel, int Suggested, int Decided, int Applied,
    int Rejected, int Withdrawn, int Expired, int Failed, int TakenBack, int Redone, int Waiting, double? RightFirstTime,
    IReadOnlyList<ReviewRecordReason> Reasons, bool MoreReasons);

internal sealed record ReviewRecordView(DateTimeOffset FromUtc, DateTimeOffset ToUtc, int MinDecided, IReadOnlyList<ReviewRecordRow> Items)
{
    /// <summary>Trial suggestions are counted in these rows (the request asked for them); by default they are left out (ADR 0026 §5.4).</summary>
    public bool IncludesTrial { get; init; }
}

/// <summary>
/// How the assistant is doing (ADR 0024 step 1): counts per agent and action over a window, read from stored change sets only.
/// For a person who holds <see cref="IVetoableAuthorizer.CanViewReviewRecordAsync"/>; the reasons of rejections only for
/// suggestions that person may see.
/// </summary>
public static class ReviewRecordEndpoints
{
    public const string DefaultPattern = "/vetoable/review-record";
    public const int DefaultDays = 30, MaxDays = 366;
    internal const int ReasonsPerAction = 20, MaySeeChecks = 200;

    public static RouteHandlerBuilder MapVetoableReviewRecord(this IEndpointRouteBuilder app, string pattern = DefaultPattern, Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? ChangeSetEventStream.Person;
        VetoableStaff.WarnIfOpen(app);
        return app.MapGet(pattern, (HttpContext http, string? agent, string? action, string? from, string? to, bool? includeTrial) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (!await MayViewAsync(sp, me, ct)) return VetoableEndpoint.Problem(http, StatusCodes.Status403Forbidden, "Only someone who may see how the assistant is doing sees its review record.");
            if (!AuditEndpoints.TryTimes(from, to, out var fromUtc, out var toUtc)) return VetoableEndpoint.BadRequest(http, "from and to must be ISO 8601 times.");
            var end = toUtc ?? (sp.GetService<IVetoableClock>() ?? new VetoableSystemClock()).UtcNow;
            var start = fromUtc ?? end.AddDays(-DefaultDays);
            if (start >= end) return VetoableEndpoint.BadRequest(http, "from must be before to.");
            if (end - start > TimeSpan.FromDays(MaxDays)) return VetoableEndpoint.BadRequest(http, $"The window is at most {MaxDays} days.");
            var rows = await ReviewRecord.ReadAsync(sp.GetRequiredService<IChangeSetStore>(), new ReviewRecordQuery(start, end, agent, action, includeTrial == true), ct);
            var shown = new List<ReviewRecordRow>();
            foreach (var r in rows) shown.Add(await ShowAsync(sp, me, r, ct));
            return VetoableHttp.Json(new ReviewRecordView(start, end, ReviewRecord.MinDecided, shown) { IncludesTrial = includeTrial == true });
        })).WithMetadata(new VetoableFeature(VetoableFeature.ReviewRecord)).Answers<ReviewRecordView>(200, 400, 401, 403);
    }

    internal static Task<bool> MayViewAsync(IServiceProvider sp, Principal me, CancellationToken ct) =>
        me.Kind == PrincipalKind.Human && me.Actor is null ? sp.GetRequiredService<IVetoableAuthorizer>().CanViewReviewRecordAsync(me, ct) : Task.FromResult(false);

    private static async Task<ReviewRecordRow> ShowAsync(IServiceProvider sp, Principal me, ReviewRow r, CancellationToken ct)
    {
        var auth = sp.GetRequiredService<IVetoableAuthorizer>();
        var service = sp.GetRequiredService<ChangeSetService>();
        var store = sp.GetRequiredService<IChangeSetStore>();
        var visible = new List<(ReviewRejection Why, ChangeSet Change)>();
        var checks = 0;
        // Newest first; one more than shown tells there are more; never more than MaySeeChecks looks at the rights.
        foreach (var rejection in r.Rejections)
        {
            if (visible.Count > ReasonsPerAction || checks >= MaySeeChecks) break;
            checks++;
            if (await store.GetAsync(rejection.ChangeSetId, ct) is { } cs && await PeopleView.MaySeeAsync(auth, me, cs, ct, service)) visible.Add((rejection, cs));
        }
        // More may follow: a 21st visible reason was found, or the rights checks ran out with rejections left.
        var more = visible.Count > ReasonsPerAction || checks >= MaySeeChecks && checks < r.Rejections.Count;
        var reasons = new List<ReviewRecordReason>();
        foreach (var (rejection, change) in visible.Take(ReasonsPerAction))
        {
            // The same card a person sees: reasons and titles are masked and cut by their rights.
            var card = await PeopleView.ShowAsync(sp, me, change, readNow: false, ct);
            var no = card.Decisions.LastOrDefault(d => d.Decision == nameof(Decision.Reject));
            reasons.Add(new ReviewRecordReason(rejection.ChangeSetId, rejection.AtUtc, no?.Reason ?? "", no?.ApproverName ?? "", card.Title));
        }
        var label = PersonCard.ActionLabel(r.Action, new PersonCard.Sources(sp.GetService<ActionRegistry>(), sp.GetService<SemanticModel>(), null));
        return new ReviewRecordRow(r.Agent, AuditNames.AgentName(sp.GetService<AgentProfiles>(), r.Agent), r.Action, label, r.Suggested, r.Decided, r.Applied,
            r.Rejected, r.Withdrawn, r.Expired, r.Failed, r.TakenBack, r.Redone, r.Waiting, r.RightFirstTime, reasons, more);
    }
}
