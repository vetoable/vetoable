using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Vetoable.AspNetCore;

/// <summary>data of a <c>changeset</c> message: only what moved, nothing that depends on the person (design U3).</summary>
internal sealed record StreamChangeSetEvent(string Type, Guid ChangeSetId, long Version);

/// <summary>data of a 'question' message: someone asked about this change (ADR 0023). No text.</summary>
internal sealed record StreamQuestionEvent(Guid ChangeSetId, long Seq);

/// <summary>data of a <c>resync</c> message: <see cref="VetoableEventStream.TooFarBehind"/> or <see cref="VetoableEventStream.UnknownCursor"/>.</summary>
internal sealed record StreamResync(string Reason);

/// <summary>
/// Endpoint metadata: the limits of a stream mapped at <see cref="Pattern"/>, so the settings page can show them (ADR 0030 §6). A copy of
/// the values, immutable: not the options object, not its partition rule or clock.
/// </summary>
internal sealed record VetoableEventStreamMapping(string Pattern, int MaxStreamsPerPerson, TimeSpan MaxDuration, TimeSpan KeepAlive, TimeSpan Poll, long ResyncAfter, bool Partitioned)
{
    public static VetoableEventStreamMapping Of(string pattern, VetoableEventStreamOptions o) =>
        new(pattern, o.MaxStreamsPerPerson, o.MaxDuration, o.KeepAlive, o.Poll, o.ResyncAfter, o.Partition is not null);
}

/// <summary>The settings of <c>/vetoable/events</c>; the defaults are the design's (§7).</summary>
public sealed class VetoableEventStreamOptions
{
    /// <summary>How often the process's one reader reads the audit log while any stream is open.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>How long a missing Seq is waited for (a transaction in flight) before it is taken for a rollback.</summary>
    public TimeSpan GapWait { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>A ": ping" comment this often keeps proxies from closing an idle stream.</summary>
    public TimeSpan KeepAlive { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>A stream ends after this; the client reconnects with Last-Event-ID.</summary>
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>Streams one person may hold in this process; a new one evicts the oldest (U4).</summary>
    public int MaxStreamsPerPerson { get; init; } = 8;
    /// <summary>A cursor more entries behind the head than this gets a resync instead of the backlog.</summary>
    public long ResyncAfter { get; init; } = 10_000;
    /// <summary>Audit entries read per query.</summary>
    public int BatchSize { get; init; } = 200;
    /// <summary>How far back the reader looks for holes of transactions still in flight when it starts.</summary>
    public int StartScan { get; init; } = 256;
    /// <summary>Entries the reader keeps for streams that are behind; a stream further behind reads its backlog itself.</summary>
    public int Retain { get; init; } = 4096;
    /// <summary>
    /// The key of the store a request uses, when the host resolves a different store per request (a tenant id): one reader per
    /// key (ADR 0017 §8). Null, or a null answer: the request's store instance itself.
    /// </summary>
    public Func<HttpContext, object?>? Partition { get; init; }
    /// <summary>How long a key without streams keeps its (stopped, empty) reader, so a reload reuses it.</summary>
    public TimeSpan FeedIdle { get; init; } = TimeSpan.FromSeconds(30);
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>
/// One live stream per page of everything a person may see (ADR 0017, design §7). One reader per process reads the audit log
/// (position = Seq, holes waited for) and fans its entries out to every open stream; each stream checks its person's rights
/// when it sends each event. Events carry only type, id and version, so windows re-read with their own rights. Messages: ready,
/// changeset, resync, evicted; id-only blocks move the cursor past what the person may not see; ": ping" keeps the connection.
/// </summary>
public static class VetoableEventStream
{
    public const string DefaultPattern = "/vetoable/events";
    public const string TooFarBehind = "too-far-behind", UnknownCursor = "unknown-cursor";

    public static IEndpointConventionBuilder MapVetoableEvents(this IEndpointRouteBuilder app, string pattern = DefaultPattern,
        Func<HttpContext, Principal?>? person = null, VetoableEventStreamOptions? options = null)
    {
        var who = person ?? ChangeSetEventStream.Person;
        VetoableStaff.WarnIfOpen(app);
        var o = options ?? new VetoableEventStreamOptions();
        // Per mapping, so per app: never shared between hosts; inside it, one reader per store (ADR 0017 §8).
        var feeds = new AuditFeeds(app.ServiceProvider, o);
        // The host's log, not a tenant's: a request may run on a tenant's services (ADR 0017 §8).
        var log = app.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger(typeof(VetoableEventStream));
        // A Delegate, not a RequestDelegate: so the endpoint carries its OpenAPI metadata like the others.
        // ?lastEventId= for a client that cannot set the header (a new EventSource after the old one gave up); the header wins.
        Func<HttpContext, string?, Task> run = async (http, lastEventId) =>
        {
            if (who(http) is not { } me) { await VetoableHttp.Unauthenticated(http).ExecuteAsync(http); return; }
            // ADR 0016 §9: not staff - 403 before the stream starts, so such a user never holds one of the person's places.
            if (!await VetoableStaff.PassesAsync(http.RequestServices, http.User)) { await VetoableEndpoint.NotStaff(http).ExecuteAsync(http); return; }
            var header = http.Request.Headers["Last-Event-ID"].ToString();
            var store = http.RequestServices.GetRequiredService<IChangeSetStore>(); // this request's: a tenant's, a cell's
            var key = o.Partition?.Invoke(http) ?? store;
            var reader = feeds.Enter(key);
            try
            {
                reader.Feed.Claim(store);
                await new EventStreamSession(http, me, o, reader.Streams, reader.Feed, store).RunAsync(header.Length > 0 ? header : lastEventId ?? "");
            }
            catch (PartitionMismatchException ex) when (!http.Response.HasStarted)
            {
                log?.LogError("Vetoable events: {Detail} Store source #{Source}.", ex.Message, Short(store.SourceId));
                await VetoableHttp.Problem(http, StatusCodes.Status500InternalServerError, VetoableProblemCodes.Misconfigured, ex.Message).ExecuteAsync(http);
            }
            finally { feeds.Exit(key, reader); }
        };
        return app.MapGet(pattern, (Delegate)run).Produces<string>(StatusCodes.Status200OK, "text/event-stream").Problems(401, 403, 500)
            .WithMetadata(new VetoableFeature(VetoableFeature.Events), feeds, VetoableEventStreamMapping.Of(pattern, o)); // a copy of the limits, for the settings page (ADR 0030 §6)
    }

    /// <summary>A short SHA-256 of a source id for logs: a data source may be free text (an Oracle descriptor), so never the id itself.</summary>
    internal static string Short(string sourceId) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sourceId)))[..12];

    internal static string Json<T>(T value) => JsonSerializer.Serialize(value, VetoableHttpJson.Options);
}
