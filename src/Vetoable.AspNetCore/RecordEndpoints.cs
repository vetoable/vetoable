using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore;

/// <summary>The record badge (ADR 0016 §2): only changes this person may see count.</summary>
/// <param name="Capped">More open changes than one answer counts (<see cref="RecordEndpoints.SummaryPage"/>): the counts are a floor.</param>
internal sealed record RecordSummary(string Entity, string Key, int Waiting, int Approved, bool Capped, Guid? LastChangeId, DateTimeOffset? LastChangedAtUtc);

/// <summary>
/// One audit entry. <see cref="Hash"/> is SHA-256 of <see cref="PrevHash"/>, seq and the stored content, by the rule of
/// <see cref="HashVersion"/> (ADR 0029 §4; 1 is the rule before it): a client can recompute it only when <see cref="Masked"/> is false. A masked entry (a person who is not an auditor, ADR 0016 §16) keeps the stored
/// hash, which will not match its masked payload: trust the server's /audit/verify for it.
/// </summary>
internal sealed record AuditEntryView(long Seq, Guid ChangeSetId, string Event, string Actor, DateTimeOffset AtUtc, string PayloadJson, string PrevHash, string Hash,
    bool Masked = false)
{
    /// <summary>The person by name ("Sam Ortiz"), "Vetoable" for the system (ADR 0016 §18); not part of the hash.</summary>
    public string ActorName { get; init; } = Actor;
    /// <summary>The agent that acted for them, by display name ("Northwind Assistant"); null when the person acted alone.</summary>
    public string? ActorAgent { get; init; }
    /// <summary>A package's own entry in people's words, from its <see cref="IAuditWords"/> (ADR 0026 §5.8); null for core events and when the package is not installed (the event name stays).</summary>
    public string? Sentence { get; init; }
    /// <summary>For an entry a package wrote: that package's name (its id when it is not installed), so a reader sees who wrote the words; null for core events (ADR 0026 point 8).</summary>
    public string? Package { get; init; }
    /// <summary>The version of the rule the hash was taken by: 1 or 2 (ADR 0029 §1).</summary>
    public int HashVersion { get; init; } = 1;

    public static AuditEntryView Of(AuditEntry e) => new(e.Seq, e.ChangeSetId, e.Event, e.ActorId, e.AtUtc, e.PayloadJson, e.PrevHash, e.Hash) { HashVersion = e.HashVersion };

    /// <summary>For a person who is not an auditor: the payload through the value safety net; <see cref="Masked"/> when it replaced anything.</summary>
    public static AuditEntryView ForPerson(AuditEntry e, IReadOnlyCollection<string> secret) =>
        PersonCard.MaskJson(e.PayloadJson, secret) is var payload && payload != e.PayloadJson ? Of(e) with { PayloadJson = payload, Masked = true } : Of(e);
}

internal sealed record RecordHistoryItem(PersonChangeSet Change, IReadOnlyList<AuditEntryView> Audit);

internal sealed record RecordHistoryPage(IReadOnlyList<RecordHistoryItem> Items, string? Next);

/// <summary>A record's badge and history for people (ADR 0016 §2, design window 5).</summary>
public static class RecordEndpoints
{
    public const string DefaultPrefix = "/vetoable/records";

    /// <summary>How many changes of a record the badge reads at most: 5 store pages of 100.</summary>
    internal const int SummaryPage = 100;

    private static readonly ChangeSetStatus[] Open = [ChangeSetStatus.Pending, ChangeSetStatus.Approved];

    public static RouteGroupBuilder MapVetoableRecords(this IEndpointRouteBuilder app, string prefix = DefaultPrefix,
        Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? ChangeSetEventStream.Person;
        var g = app.MapGroup(prefix).WithMetadata(new VetoableFeature(VetoableFeature.Records));
        VetoableStaff.WarnIfOpen(app);

        // The key is in the query: it may hold "/", which a path segment cannot carry unambiguously (review E2-2).
        g.MapGet("{entity}/summary", (HttpContext http, string entity, string? key) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (key is null) return VetoableEndpoint.BadRequest(http, "key is needed.");
            var record = new RecordRef(entity, key);
            if (!await MayReadAsync(sp, me, record, ct)) return NotFound(http);
            // One more than is counted: whether there are more is known, not guessed from a full store page (review E2-3).
            var (seen, more) = await ChangeSetList.VisiblePageAsync(sp, me, new ChangeSetPageQuery(Open, SummaryPage + 1, Record: record), _ => true, ct,
                storePage: SummaryPage);
            var open = seen.Take(SummaryPage).ToList();
            var (newest, _) = await ChangeSetList.VisiblePageAsync(sp, me,
                new ChangeSetPageQuery(Enum.GetValues<ChangeSetStatus>(), 1, Record: record), _ => true, ct, storePage: SummaryPage);
            var last = newest.Count == 0 ? null : newest[0].Change;
            return VetoableHttp.Json(new RecordSummary(entity, key,
                open.Count(i => i.Change.Status == ChangeSetStatus.Pending), open.Count(i => i.Change.Status == ChangeSetStatus.Approved),
                Capped: seen.Count > SummaryPage || more is not null, last?.Id, last?.CreatedAtUtc));
        })).Answers<RecordSummary>(200, 400, 401, 403, 404);

        g.MapGet("{entity}/history", (HttpContext http, string entity, string? key, string? cursor, int? limit) =>
            VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
            {
                if (key is null) return VetoableEndpoint.BadRequest(http, "key is needed.");
                if (VetoableEndpoint.Limit(limit) is not { } size) return VetoableEndpoint.BadRequest(http, "limit must be 1 to 100.");
                var after = cursor is null ? null : ChangeSetList.Decode(cursor, sp);
                if (cursor is not null && after is null) return VetoableEndpoint.BadRequest(http, "cursor is not one this server gave.");
                var record = new RecordRef(entity, key);
                if (!await MayReadAsync(sp, me, record, ct)) return NotFound(http);
                var (items, next) = await ChangeSetList.VisiblePageAsync(sp, me,
                    new ChangeSetPageQuery(Enum.GetValues<ChangeSetStatus>(), size, after, Record: record), _ => true, ct);
                var store = sp.GetRequiredService<IChangeSetStore>();
                var auditor = await AuditEndpoints.IsAuditorAsync(sp, me, ct);
                var names = new AuditNames(sp);
                var page = new List<RecordHistoryItem>();
                foreach (var (change, shown) in items)
                {
                    var secret = auditor ? [] : await AuditEndpoints.SecretAsync(sp, change, ct);
                    page.Add(new RecordHistoryItem(shown, await names.NameAsync((await store.GetAuditAsync(change.Id, ct)).Select(e => AuditEntryView.ForPerson(e, secret)), ct)));
                }
                return VetoableHttp.Json(new RecordHistoryPage(page, next is null ? null : ChangeSetList.Encode(next, sp)));
            })).Answers<RecordHistoryPage>(200, 400, 401, 403, 404);
        return g;
    }

    /// <summary>May this person read the record: the entity (host rights) and the row as it is now (row scope, ADR 0006)?</summary>
    public static async Task<bool> MayReadAsync(IServiceProvider sp, Principal me, RecordRef record, CancellationToken ct) =>
        await PackageAwareAuthorizer.Wrap(sp.GetRequiredService<IVetoableAuthorizer>(), sp.GetService<IPackageEntityMap>()).CanReadAsync(me, record.Entity, ct)
        && (sp.GetService<IRowScopeCheck>() is not { } rows || await rows.CanSeeRowAsync(me, record, ct));

    private static IResult NotFound(HttpContext http) =>
        VetoableHttp.Problem(http, StatusCodes.Status404NotFound, VetoableProblemCodes.NotFound, "There is no such record, or you may not see it.");
}
