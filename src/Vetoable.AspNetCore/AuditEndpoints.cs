using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore;

/// <summary>A page of the audit log, oldest first (ADR 0016 §4). <see cref="Next"/> is null at the end.</summary>
internal sealed record AuditPage(IReadOnlyList<AuditEntryView> Items, string? Next);

/// <summary>The last line of an export: the verify of the whole log up to <see cref="UpToSeq"/>, the export's own head.</summary>
internal sealed record AuditExportEnd(AuditVerifyResult Verify, long UpToSeq);

/// <summary>
/// The audit log for people (ADR 0016 §3-4, design window 7): pages with filters, verify, JSON-lines export. An auditor
/// (<see cref="IVetoableAuthorizer.CanReadAuditAsync"/>) reads all of it; anyone else only the entries of one change they may see.
/// </summary>
public static class AuditEndpoints
{
    public const string DefaultPrefix = "/vetoable/audit";
    public const int DefaultLimit = 100, MaxLimit = 500;
    public const string JsonLines = "application/x-ndjson";

    /// <summary>How long an export waits for a gap below its head: a transaction that took its seq and still commits.</summary>
    internal static TimeSpan GapWait { get; set; } = TimeSpan.FromSeconds(2);

    public static RouteGroupBuilder MapVetoableAudit(this IEndpointRouteBuilder app, string prefix = DefaultPrefix, Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? ChangeSetEventStream.Person;
        var g = app.MapGroup(prefix).WithMetadata(new VetoableFeature(VetoableFeature.Audit));
        VetoableStaff.WarnIfOpen(app);

        g.MapGet("", (HttpContext http, Guid? changeSet, string? record, string? actor, string? from, string? to, string? cursor, int? limit) =>
            VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
            {
                if (VetoableEndpoint.Limit(limit, DefaultLimit, MaxLimit) is not { } size) return Bad(http, $"limit must be 1 to {MaxLimit}.");
                if (!TryTimes(from, to, out var fromUtc, out var toUtc)) return Bad(http, "from and to must be ISO 8601 times.");
                var after = cursor is null ? 0 : Decode(cursor);
                if (after is null) return Bad(http, "cursor is not one this server gave.");
                RecordRef? on = null;
                if (record is not null && (on = RecordRef.Parse(record)) is null) return Bad(http, "record must be Entity:key.");
                IReadOnlyCollection<string>? secret = null; // an auditor reads the log as written
                if (!await IsAuditorAsync(sp, me, ct))
                {
                    // Not an auditor: the entries of one change this person may see (windows 2 and 5), nothing wider.
                    if (changeSet is not { } id || on is not null || actor is not null)
                        return Forbidden(http, "Only an auditor reads the audit log beyond one change you may see.");
                    if (await VisibleAsync(sp, me, id, ct) is not { } visible) return VetoableHttp.NotFound(http);
                    secret = await SecretAsync(sp, visible, ct);
                }
                var page = await sp.GetRequiredService<IChangeSetStore>().GetAuditPageAsync(
                    new AuditPageQuery(size, after.Value, changeSet, on, actor, fromUtc, toUtc), ct);
                return VetoableHttp.Json(new AuditPage(await new AuditNames(sp).NameAsync(page.Select(e => secret is null ? AuditEntryView.Of(e) : AuditEntryView.ForPerson(e, secret)), ct),
                    page.Count == size ? Encode(page[^1].Seq) : null));
            })).Answers<AuditPage>(200, 400, 401, 403, 404);

        g.MapGet("verify", (HttpContext http, Guid? changeSet) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            var store = sp.GetRequiredService<IChangeSetStore>();
            var auditor = await IsAuditorAsync(sp, me, ct);
            if (changeSet is not { } id)
                return auditor ? VetoableHttp.Json(await AuditVerifier.VerifyAllAsync(store, ct)) : Forbidden(http, "Only an auditor verifies the whole log.");
            var cs = auditor ? await store.GetAsync(id, ct) : await VisibleAsync(sp, me, id, ct);
            return cs is null ? VetoableHttp.NotFound(http) : VetoableHttp.Json(await AuditVerifier.VerifyAsync(store, cs, ct));
        })).Answers<AuditVerifyResult>(200, 401, 403, 404);

        g.MapGet("export", (HttpContext http, string? from, string? to) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (!TryTimes(from, to, out var fromUtc, out var toUtc)) return Bad(http, "from and to must be ISO 8601 times.");
            if (!await IsAuditorAsync(sp, me, ct)) return Forbidden(http, "Only an auditor exports the audit log.");
            var store = sp.GetRequiredService<IChangeSetStore>();
            var names = new AuditNames(sp);
            return Results.Stream(async body =>
            {
                // One snapshot (review E2A-1): the head is fixed first, gaps below it are waited for, and the lines and the
                // verify line describe the log up to that same head.
                var head = await store.GetAuditHeadAsync(ct);
                await AuditVerifier.SettleAsync(store, head, GapWait, ct);
                long after = 0;
                while (true)
                {
                    var page = await store.GetAuditPageAsync(new AuditPageQuery(MaxLimit, after, FromUtc: fromUtc, ToUtc: toUtc, UpToSeq: head), ct);
                    foreach (var e in page) await Line(body, await names.NameAsync(AuditEntryView.Of(e), ct), ct);
                    if (page.Count < MaxLimit) break;
                    after = page[^1].Seq;
                }
                await Line(body, new AuditExportEnd(await AuditVerifier.VerifyAllAsync(store, ct, upToSeq: head), head), ct);
            }, JsonLines);
        })).Produces<string>(StatusCodes.Status200OK, JsonLines).Problems(400, 401, 403);
        return g;
    }

    /// <summary>May this person read the whole log? Asked of the host's authorizer; a person acting alone only.</summary>
    internal static Task<bool> IsAuditorAsync(IServiceProvider sp, Principal me, CancellationToken ct) =>
        me.Kind == PrincipalKind.Human && me.Actor is null ? sp.GetRequiredService<IVetoableAuthorizer>().CanReadAuditAsync(me, ct) : Task.FromResult(false);

    /// <summary>The values the safety net masks in what a person reads of this change (ADR 0016 §14); none without ISensitiveValues.</summary>
    internal static async Task<IReadOnlyCollection<string>> SecretAsync(IServiceProvider sp, ChangeSet cs, CancellationToken ct) =>
        sp.GetService<ISensitiveValues>() is { } sensitive ? await sensitive.OfAsync(cs, ct) : [];

    private static async Task<ChangeSet?> VisibleAsync(IServiceProvider sp, Principal me, Guid id, CancellationToken ct) =>
        await sp.GetRequiredService<IChangeSetStore>().GetAsync(id, ct) is { } cs
        && await PeopleView.MaySeeAsync(sp.GetRequiredService<IVetoableAuthorizer>(), me, cs, ct, sp.GetRequiredService<ChangeSetService>()) ? cs : null;

    private static async Task Line(Stream body, object value, CancellationToken ct)
    {
        await JsonSerializer.SerializeAsync(body, value, value.GetType(), VetoableHttpJson.Options, ct);
        await body.WriteAsync("\n"u8.ToArray(), ct);
    }

    /// <summary>ISO 8601 only (review E2A-3): a date, or a date and time with an optional zone; without a zone, UTC.</summary>
    private static readonly string[] Iso = ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd'T'HH:mmzzz", "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];

    internal static bool TryTimes(string? from, string? to, out DateTimeOffset? fromUtc, out DateTimeOffset? toUtc)
    {
        (fromUtc, toUtc) = (null, null);
        static bool One(string text, out DateTimeOffset at) =>
            DateTimeOffset.TryParseExact(text, Iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out at);
        if (from is not null) { if (!One(from, out var f)) return false; fromUtc = f; }
        if (to is not null) { if (!One(to, out var t)) return false; toUtc = t; }
        return true;
    }

    private static IResult Bad(HttpContext http, string detail) => VetoableEndpoint.BadRequest(http, detail);
    private static IResult Forbidden(HttpContext http, string detail) => VetoableEndpoint.Problem(http, StatusCodes.Status403Forbidden, detail);

    private static string Encode(long seq) => Base64Url.EncodeToString(Encoding.ASCII.GetBytes("a" + seq.ToString(CultureInfo.InvariantCulture)));

    private static long? Decode(string cursor)
    {
        try
        {
            var text = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(cursor));
            return text.StartsWith('a') && long.TryParse(text[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var seq) ? seq : null;
        }
        catch (FormatException) { return null; }
    }
}
