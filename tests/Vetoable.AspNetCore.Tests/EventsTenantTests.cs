using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0017 §8: one host maps /vetoable/events once, and each request runs on its tenant's services - its own store, like a
/// SaaS per tenant or the sandbox per cell. One reader per store: a tenant never hears another tenant's log.
/// </summary>
public class EventsTenantTests
{
    /// <summary>The host names the partition: the tenant, whatever store instance a request gets.</summary>
    public static readonly VetoableEventStreamOptions ByTenant = new()
    {
        Poll = TimeSpan.FromMilliseconds(50), FeedIdle = TimeSpan.FromMilliseconds(200),
        Partition = http => http.Request.Query["tenant"].ToString() is { Length: > 0 } t ? t : null,
    };

    /// <summary>A Partition gone wrong: one key, whatever the tenant.</summary>
    public static readonly VetoableEventStreamOptions OneKeyForAll = new()
    {
        Poll = TimeSpan.FromMilliseconds(50), FeedIdle = TimeSpan.FromMilliseconds(200), Partition = _ => "same",
    };

    /// <summary>A host that makes its store per request: a new instance over the tenant's database every time.</summary>
    private sealed class StorePerRequest(IServiceProvider inner, Func<IServiceProvider, IChangeSetStore> make) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(IChangeSetStore) ? make(inner) : inner.GetService(type);
    }

    private static IChangeSetStore Ef(IServiceProvider sp) =>
        new EfChangeSetStore<Vetoable.EntityFrameworkCore.Tests.ShopDb>(sp.GetRequiredService<IServiceScopeFactory>());

    /// <summary>A host's own store, made per request, that does not name its log: SourceId is the default, per instance.</summary>
    public class PlainStore(IChangeSetStore inner) : IChangeSetStore
    {
        protected IChangeSetStore Inner => inner;
        public Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.InsertAsync(c, a, e, ct);
        public Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long v, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct) => inner.TryInsertWithAsync(c, a, e, o, v, oa, oe, ct);
        public Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.TryUpdateAsync(n, v, a, e, ct);
        public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => inner.ListAsync(s, l, ct);
        public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) => inner.ListPageAsync(q, ct);
        public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => inner.ListDueAsync(now, l, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => inner.GetAuditAsync(id, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) => inner.GetAuditPageAsync(q, ct);
        public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
        public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long after, int l, CancellationToken ct) => inner.GetAuditAfterAsync(after, l, ct);
        public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long after, CancellationToken ct) => inner.GetEventsAsync(id, after, ct);
    }

    /// <summary>The same store, naming its log as the documentation asks: the same value for the same audit log.</summary>
    public sealed class NamedStore(IChangeSetStore inner) : PlainStore(inner), IChangeSetStore
    {
        string IChangeSetStore.SourceId => Inner.SourceId;
    }

    /// <summary>What the host logged.</summary>
    public sealed class LogLines : Microsoft.Extensions.Logging.ILoggerProvider
    {
        public List<string> Lines { get; } = [];
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string category) => new Line(this);
        public void Dispose() { }

        private sealed class Line(LogLines all) : Microsoft.Extensions.Logging.ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
            {
                lock (all.Lines) all.Lines.Add($"{level}: {format(state, ex)}");
            }
        }
    }

    /// <summary>The sandbox's CellBinding in small: ?tenant=a|b puts that tenant's services under the request.</summary>
    private sealed class TenantBinding(Func<string?, IServiceProvider?> tenant, Func<IServiceProvider, IChangeSetStore>? storePerRequest = null) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, go) =>
            {
                if (tenant(http.Request.Query["tenant"]) is not { } services) { await go(); return; }
                var host = http.RequestServices;
                await using var scope = services.CreateAsyncScope();
                http.RequestServices = storePerRequest is { } make ? new StorePerRequest(scope.ServiceProvider, make) : scope.ServiceProvider;
                try { await go(); }
                finally { http.RequestServices = host; }
            });
            next(app);
        };
    }

    private static WebShop Front(WebShop a, WebShop b, Func<IServiceProvider, IChangeSetStore>? storePerRequest = null, LogLines? log = null) =>
        new(builder =>
        {
            builder.Services.AddSingleton<IStartupFilter>(new TenantBinding(t => t == "a" ? a.Services : t == "b" ? b.Services : null, storePerRequest));
            if (log is not null) builder.Logging.AddProvider(log);
        });

    /// <summary>A stream of one tenant, signed in with that tenant's token.</summary>
    private static async Task<SseReader> Tab(WebShop front, WebShop tenant, string name, string user, string path = "/fast/events")
    {
        var r = await SseReader.Open(front, null, $"{path}?tenant={name}", token: tenant.Token(user));
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal("ready", (await r.NextEvent()).Event);
        return r;
    }

    private static Task<ChangeSet> Propose(WebShop shop, decimal amount) =>
        shop.Services.GetRequiredService<ChangeSetService>().ProposeAsync(
            shop.Services.GetRequiredService<ActionRegistry>().Call("refunds.issue", new { orderId = 1048, amount, reason = "damaged" }),
            Principal.Human("jordan"), InitiatorKind.Human);

    private static AuditFeeds Readers(WebShop shop, string path = "/fast/events") =>
        shop.Services.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .First(e => e.RoutePattern.RawText == path).Metadata.GetMetadata<AuditFeeds>()!;

    private static Guid ChangeOf(SseMessage m) => m.Json.GetProperty("changeSetId").GetGuid();

    [Fact]
    public async Task Two_tenants_with_their_own_stores_each_hear_only_their_own_changes()
    {
        await using var a = new WebShop();
        await using var b = new WebShop();
        await using var front = Front(a, b);
        await using var jordanA = await Tab(front, a, "a", "jordan");
        await using var priyaA = await Tab(front, a, "a", "priya");
        await using var jordanB = await Tab(front, b, "b", "jordan");
        await using var priyaB = await Tab(front, b, "b", "priya");
        Assert.Equal(2, Readers(front).Count); // one reader per store

        var inA = await Propose(a, 20m); // Seq 1 in A's log
        Assert.Equal(inA.Id, ChangeOf(await jordanA.NextEvent()));
        Assert.Equal(inA.Id, ChangeOf(await priyaA.NextEvent()));
        var inB = await Propose(b, 30m); // Seq 1 in B's log too: the same number, another log
        Assert.Equal(inB.Id, ChangeOf(await jordanB.NextEvent())); // B's first event is B's own: nothing of A came first
        Assert.Equal(inB.Id, ChangeOf(await priyaB.NextEvent()));
        await Task.Delay(300);
        foreach (var (tab, other) in new[] { (jordanA, inB.Id), (priyaA, inB.Id), (jordanB, inA.Id), (priyaB, inA.Id) })
            Assert.DoesNotContain(await tab.During(TimeSpan.FromMilliseconds(200)), m => m.Event == "changeset" && ChangeOf(m) == other);
    }

    [Fact]
    public async Task The_eight_streams_per_person_count_per_tenant()
    {
        await using var a = new WebShop();
        await using var b = new WebShop();
        await using var front = Front(a, b);
        var tabs = new List<SseReader>();
        try
        {
            for (var i = 0; i < 8; i++) tabs.Add(await Tab(front, a, "a", "priya"));
            tabs.Add(await Tab(front, b, "b", "priya")); // the same person id in another tenant: another count
            var inA = await Propose(a, 20m);
            foreach (var tab in tabs.Take(8)) Assert.Equal(inA.Id, ChangeOf(await tab.NextEvent())); // none was evicted
        }
        finally
        {
            foreach (var t in tabs) await t.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_reader_is_dropped_after_the_last_stream_of_its_store_closes_and_made_again_on_demand()
    {
        await using var a = new WebShop();
        await using var b = new WebShop();
        await using var front = Front(a, b);
        var readers = Readers(front);
        var tabA = await Tab(front, a, "a", "jordan");
        var secondA = await Tab(front, a, "a", "priya");
        await using var tabB = await Tab(front, b, "b", "jordan");
        Assert.Equal(2, readers.Count);

        await secondA.DisposeAsync();
        await Task.Delay(600); // past FeedIdle: A still has a stream, so its reader stays
        Assert.Equal(2, readers.Count);
        var still = await Propose(a, 10m);
        Assert.Equal(still.Id, ChangeOf(await tabA.NextEvent()));
        await tabA.DisposeAsync();
        await Until(() => readers.Count == 1); // FeedIdle (200 ms here) after A's last stream
        await using var again = await Tab(front, a, "a", "jordan"); // made again on demand, and it works
        Assert.Equal(2, readers.Count);
        var inA = await Propose(a, 20m);
        Assert.Equal(inA.Id, ChangeOf(await again.NextEvent()));

        // A reload: the last stream closes and another opens within FeedIdle - the same reader, kept while it has a stream.
        await again.DisposeAsync();
        await using var reload = await Tab(front, a, "a", "jordan");
        await Task.Delay(600);
        Assert.Equal(2, readers.Count);
    }

    [Fact]
    public async Task A_store_made_per_request_shares_one_reader_per_tenant_when_the_host_names_the_partition()
    {
        await using var a = new WebShop();
        await using var b = new WebShop();
        await using var front = Front(a, b, storePerRequest: Ef);
        await using var one = await Tab(front, a, "a", "jordan", "/tenant/events");
        await using var two = await Tab(front, a, "a", "priya", "/tenant/events");
        await using var other = await Tab(front, b, "b", "jordan", "/tenant/events");
        Assert.Equal(2, Readers(front, "/tenant/events").Count); // by tenant, not by store instance
        await using var bare1 = await Tab(front, a, "a", "jordan");
        await using var bare2 = await Tab(front, a, "a", "priya");
        Assert.Equal(2, Readers(front).Count); // without Partition: a key per stream - not shared, still correct

        var inA = await Propose(a, 20m);
        foreach (var tab in new[] { one, two, bare1, bare2 }) Assert.Equal(inA.Id, ChangeOf(await tab.NextEvent()));
        var inB = await Propose(b, 30m);
        Assert.Equal(inB.Id, ChangeOf(await other.NextEvent()));
    }

    /// <summary>
    /// ADR 0017 §8, fail closed: a Partition that gives two tenants' stores one key must not mix their logs. The second store
    /// is refused before its stream starts (500 misconfigured), and nothing of the other database ever reaches it.
    /// </summary>
    [Fact]
    public async Task One_key_for_two_stores_refuses_the_second_and_never_mixes_their_logs()
    {
        await using var a = new WebShop();
        await using var b = new WebShop();
        var log = new LogLines();
        await using var front = Front(a, b, log: log);
        await using var inA = await Tab(front, a, "a", "jordan", "/constant/events");

        using var http = front.Http(b.Token("jordan"));
        using var refused = await http.GetAsync("/constant/events?tenant=b", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.InternalServerError, refused.StatusCode);
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
        var problem = System.Text.Json.JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("misconfigured", problem.GetProperty("code").GetString());
        Assert.Contains("Partition returned one key for two different stores", problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("per instance", problem.GetProperty("detail").GetString()); // these stores name their logs
        // Logged with a short hash of the source, never the source itself (a data source may be free text).
        var sourceB = b.Services.GetRequiredService<IChangeSetStore>().SourceId;
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sourceB)))[..12];
        string[] errors;
        lock (log.Lines) errors = log.Lines.Where(l => l.StartsWith("Error") && l.Contains("Partition")).ToArray();
        Assert.Contains(errors, l => l.Contains(hash));
        Assert.DoesNotContain(errors, l => l.Contains(sourceB) || l.Contains("file:shop"));

        var bChange = await Propose(b, 30m); // B's Seq 1, A's number too
        var aChange = await Propose(a, 20m);
        var heard = await inA.EventsUntil((await a.Services.GetRequiredService<IChangeSetStore>().GetAuditHeadAsync(default)));
        Assert.Equal([aChange.Id], heard.Where(m => m.Event == "changeset").Select(ChangeOf)); // only its own log, the same person not evicted
        Assert.DoesNotContain(heard, m => m.Event == "changeset" && ChangeOf(m) == bChange.Id);
    }

    /// <summary>
    /// ADR 0017 §8: a store the host makes per request without naming its log is a new source every time. Under a Partition key
    /// the second stream of the same tenant is refused, and the error says what to implement; once the store names its log, the
    /// two streams share the tenant's reader.
    /// </summary>
    [Fact]
    public async Task A_store_made_per_request_without_its_own_SourceId_is_refused_with_what_to_implement()
    {
        await using var a = new WebShop();
        await using var b = new WebShop();
        await using (var plain = Front(a, b, storePerRequest: sp => new PlainStore(sp.GetRequiredService<IChangeSetStore>())))
        {
            await using var first = await Tab(plain, a, "a", "jordan", "/tenant/events");
            using var http = plain.Http(a.Token("priya"));
            using var refused = await http.GetAsync("/tenant/events?tenant=a", HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal(HttpStatusCode.InternalServerError, refused.StatusCode);
            var detail = System.Text.Json.JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString()!;
            Assert.Contains("This store's SourceId is per instance.", detail);
            Assert.Contains("A store made per request must implement IChangeSetStore.SourceId (the same value for the same audit log) to share a Partition key.", detail);
            var cs = await Propose(a, 20m);
            Assert.Equal(cs.Id, ChangeOf(await first.NextEvent())); // the first stream goes on
        }
        await using var named = Front(a, b, storePerRequest: sp => new NamedStore(sp.GetRequiredService<IChangeSetStore>()));
        await using var one = await Tab(named, a, "a", "jordan", "/tenant/events");
        await using var two = await Tab(named, a, "a", "priya", "/tenant/events");
        Assert.Equal(1, Readers(named, "/tenant/events").Count);
        var next = await Propose(a, 21m);
        Assert.Equal(next.Id, ChangeOf(await one.NextEvent()));
        Assert.Equal(next.Id, ChangeOf(await two.NextEvent()));
    }

    [Fact]
    public async Task A_store_names_its_log_the_database_for_Entity_Framework_the_instance_otherwise()
    {
        await using var a = new WebShop();
        await using var b = new WebShop();
        var scopes = a.Services.GetRequiredService<IServiceScopeFactory>();
        IChangeSetStore one = new EfChangeSetStore<Vetoable.EntityFrameworkCore.Tests.ShopDb>(scopes), two = new EfChangeSetStore<Vetoable.EntityFrameworkCore.Tests.ShopDb>(scopes);
        Assert.Equal(one.SourceId, two.SourceId); // two instances over one database: one log
        Assert.NotEqual(one.SourceId, b.Services.GetRequiredService<IChangeSetStore>().SourceId); // another database
        Assert.DoesNotContain("Password", one.SourceId, StringComparison.OrdinalIgnoreCase);
        IChangeSetStore m1 = new InMemoryChangeSetStore(), m2 = new InMemoryChangeSetStore();
        Assert.NotEqual(m1.SourceId, m2.SourceId);
        Assert.Equal(m1.SourceId, m1.SourceId);
    }

    /// <summary>
    /// Review (hang): streams of one store open and close at once, again and again, around FeedIdle - a reader being stopped,
    /// another stream joining while it stops, its key removed while one joins. Every stream starts, hears what follows, and the
    /// store keeps one reader at most.
    /// </summary>
    [Fact]
    public async Task Streams_opening_and_closing_around_FeedIdle_always_start_and_share_at_most_one_reader()
    {
        await using var a = new WebShop();
        await using var b = new WebShop();
        await using var front = Front(a, b);
        var readers = Readers(front);
        var rnd = new Random(Environment.TickCount);
        for (var round = 0; round < 12; round++)
        {
            var tabs = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Tab(front, a, "a", i % 2 == 0 ? "jordan" : "priya")));
            Assert.True(readers.Count <= 1, $"round {round}: {readers.Count} readers");
            var cs = await Propose(a, 5m + round);
            foreach (var tab in tabs) Assert.Equal(cs.Id, ChangeOf(await tab.NextEvent()));
            await Task.WhenAll(tabs.Select(t => t.DisposeAsync().AsTask()));
            await Task.Delay(rnd.Next(0, 300)); // before, around and after FeedIdle (200 ms)
        }
        await Until(() => readers.Count == 0);
    }

    private static async Task Until(Func<bool> condition)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "timed out");
            await Task.Delay(50);
        }
    }
}
