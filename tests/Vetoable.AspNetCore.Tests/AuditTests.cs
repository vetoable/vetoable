using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §3-4 (design window 7): the audit log for auditors; one change's entries for whoever may see it.</summary>
public class AuditTests
{
    private const string P = "/vetoable/changesets", A = "/vetoable/audit";

    private static WebShop Shop(string? auditors = "alex", bool policy = false) => new(b =>
    {
        if (auditors is not null) b.Configuration["Vetoable:Auditors"] = auditors;
        if (policy) b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Audit, p => p.RequireRole("auditor")));
    });

    private static async Task<Guid> Propose(WebShop shop, string who, decimal amount) =>
        (await shop.Http(shop.Token(who)).Send(HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount, reason = "late" } }))
        .Body.GetProperty("id").GetGuid();

    private static Task<(int Status, JsonElement Body, string? ETag)> Get(WebShop shop, string? who, string path) =>
        shop.Http(who is null ? null : shop.Token(who)).Send(HttpMethod.Get, path);

    private static List<string> Events(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("event").GetString()!).ToList();

    [Fact]
    public async Task An_auditor_reads_the_whole_log_in_pages_with_filters()
    {
        await using var shop = Shop();
        var a = await Propose(shop, "jordan", 1);
        var b = await Propose(shop, "jordan", 2);
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{a}/reject", new { reason = "no" });
        var (status, all, _) = await Get(shop, "alex", A);
        Assert.Equal(200, status);
        Assert.Equal(["Proposed", "Proposed", "Rejected"], Events(all));
        var (_, first, _) = await Get(shop, "alex", $"{A}?limit=2");
        var (_, rest, _) = await Get(shop, "alex", $"{A}?limit=2&cursor={Uri.EscapeDataString(first.GetProperty("next").GetString()!)}");
        Assert.Equal(["Rejected"], Events(rest));
        Assert.Equal(JsonValueKind.Null, rest.GetProperty("next").ValueKind);
        Assert.Equal(["Proposed"], Events((await Get(shop, "alex", $"{A}?changeSet={b}")).Body));
        Assert.Equal(["Rejected"], Events((await Get(shop, "alex", $"{A}?actor=priya")).Body));
        Assert.Equal(3, Events((await Get(shop, "alex", $"{A}?record=Order:1048")).Body).Count);
        Assert.Empty(Events((await Get(shop, "alex", $"{A}?from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(1).ToString("O"))}")).Body));
        Assert.Equal(400, (await Get(shop, "alex", $"{A}?from=yesterday")).Status);
        Assert.Equal(400, (await Get(shop, "alex", $"{A}?limit=501")).Status);
    }

    [Fact]
    public async Task Anyone_else_reads_only_the_entries_of_a_change_they_may_see()
    {
        await using var shop = Shop();
        var id = await Propose(shop, "jordan", 1);
        Assert.Equal(["Proposed"], Events((await Get(shop, "jordan", $"{A}?changeSet={id}")).Body)); // the author
        Assert.Equal(["Proposed"], Events((await Get(shop, "priya", $"{A}?changeSet={id}")).Body)); // an approver
        Assert.Equal(403, (await Get(shop, "priya", A)).Status);
        Assert.Equal("forbidden", (await Get(shop, "priya", $"{A}?changeSet={id}&actor=jordan")).Body.GetProperty("code").GetString());
        Assert.Equal(404, (await Get(shop, "bob", $"{A}?changeSet={id}")).Status); // may not see it: like a missing change
        Assert.Equal(401, (await Get(shop, null, A)).Status);
    }

    [Fact]
    public async Task The_right_is_closed_by_default_and_never_an_agents()
    {
        await using var closed = Shop(auditors: null);
        await Propose(closed, "jordan", 1);
        Assert.Equal(403, (await Get(closed, "alex", A)).Status); // no list: nobody
        await using var shop = Shop();
        var auth = shop.Services.GetRequiredService<IVetoableAuthorizer>();
        Assert.True(await auth.CanReadAuditAsync(Principal.Human("alex"), default));
        Assert.False(await auth.CanReadAuditAsync(Principal.Human("alex").Via(Principal.Agent("agent:refunds")), default));
        Assert.False(await auth.CanReadAuditAsync(Principal.Agent("alex"), default));
        Assert.False(await ((IVetoableAuthorizer)new NoAuditAuthorizer()).CanReadAuditAsync(Principal.Human("alex"), default)); // a host's own authorizer: closed
    }

    private sealed class NoAuditAuthorizer : IVetoableAuthorizer
    {
        public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(true);
    }

    [Fact]
    public async Task A_host_policy_decides_instead_of_the_list()
    {
        await using var shop = Shop(auditors: "alex", policy: true);
        shop.Users.Roles["carol"] = ["auditor"];
        await Propose(shop, "jordan", 1);
        Assert.Equal(200, (await Get(shop, "carol", A)).Status);
        Assert.Equal(403, (await Get(shop, "alex", A)).Status); // on the list, but the policy says who
    }

    [Fact]
    public async Task Verify_says_intact_then_finds_an_entry_changed_in_the_database()
    {
        await using var shop = Shop();
        var id = await Propose(shop, "jordan", 1);
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        var (_, ok, _) = await Get(shop, "jordan", $"{A}/verify?changeSet={id}");
        Assert.True(ok.GetProperty("intact").GetBoolean());
        Assert.Equal(["ok", "ok"], ok.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("state").GetString()));
        Assert.True((await Get(shop, "alex", $"{A}/verify")).Body.GetProperty("intact").GetBoolean());

        var first = shop.Query(db => db.Set<AuditRow>().Where(r => r.ChangeSetId == id).OrderBy(r => r.Seq).First().Seq);
        shop.Query(db => db.Set<AuditRow>().Where(r => r.Seq == first).ExecuteUpdate(s => s.SetProperty(r => r.PayloadJson, "{\"amount\":1000}")));
        var (_, broken, _) = await Get(shop, "jordan", $"{A}/verify?changeSet={id}");
        Assert.False(broken.GetProperty("intact").GetBoolean());
        Assert.Equal(first, broken.GetProperty("firstBroken").GetInt64());
        Assert.Equal(["broken", "unchecked"], broken.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("state").GetString()));
        Assert.Equal("entry-changed", broken.GetProperty("problems")[0].GetProperty("code").GetString());
        var whole = (await Get(shop, "alex", $"{A}/verify")).Body;
        Assert.Equal(first, whole.GetProperty("firstBroken").GetInt64());
        Assert.Equal(403, (await Get(shop, "jordan", $"{A}/verify")).Status);
        Assert.Equal(404, (await Get(shop, "bob", $"{A}/verify?changeSet={id}")).Status);
    }

    [Fact]
    public async Task Export_is_one_entry_per_line_and_the_verify_of_the_whole_log_last_for_auditors_only()
    {
        await using var shop = Shop();
        await Propose(shop, "jordan", 1);
        await Propose(shop, "jordan", 2);
        using var res = await shop.Http(shop.Token("alex")).GetAsync($"{A}/export");
        Assert.Equal("application/x-ndjson", res.Content.Headers.ContentType?.MediaType);
        var lines = (await res.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.Equal(3, lines.Count);
        Assert.All(lines.Take(2), l => Assert.Equal("Proposed", l.GetProperty("event").GetString()));
        Assert.True(lines[^1].GetProperty("verify").GetProperty("intact").GetBoolean());
        Assert.Equal(2, lines[^1].GetProperty("verify").GetProperty("checked").GetInt64());
        Assert.Equal(lines[1].GetProperty("seq").GetInt64(), lines[^1].GetProperty("upToSeq").GetInt64());
        Assert.Equal(403, (await Get(shop, "priya", $"{A}/export")).Status);
    }

    [Fact]
    public async Task An_export_while_others_write_is_one_snapshot_its_lines_and_its_verify_up_to_one_head()
    {
        await using var shop = Shop();
        for (var i = 1; i <= 20; i++) await Propose(shop, "jordan", i);
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(async () =>
        {
            var n = 0;
            while (!stop.IsCancellationRequested) { await Propose(shop, "jordan", 1 + n++ % 40); }
            return n;
        });
        for (var round = 0; round < 3; round++)
        {
            using var res = await shop.Http(shop.Token("alex")).GetAsync($"{A}/export");
            var lines = (await res.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
            var end = lines[^1];
            var head = end.GetProperty("upToSeq").GetInt64();
            var seqs = lines.SkipLast(1).Select(l => l.GetProperty("seq").GetInt64()).ToList();
            Assert.All(seqs, s => Assert.True(s <= head));
            Assert.Equal(seqs.Count, end.GetProperty("verify").GetProperty("checked").GetInt64()); // the verify line is about these lines
            Assert.Equal(Enumerable.Range(1, (int)head).Select(i => (long)i), seqs); // no gap below the head: nothing skipped
            Assert.True(end.GetProperty("verify").GetProperty("intact").GetBoolean(), end.ToString());
        }
        stop.Cancel();
        Assert.True(await writer > 0);
    }

    [Theory]
    [InlineData("12/09/2026")] [InlineData("yesterday")] [InlineData("2026-12-09 10:00")] [InlineData("2026-13-01")]
    public async Task Times_are_ISO_8601_only(string time)
    {
        await using var shop = Shop();
        Assert.Equal(400, (await Get(shop, "alex", $"{A}?from={Uri.EscapeDataString(time)}")).Status);
        Assert.Equal(400, (await Get(shop, "alex", $"{A}/export?to={Uri.EscapeDataString(time)}")).Status);
        Assert.Equal(200, (await Get(shop, "alex", $"{A}?from=2026-12-09&to={Uri.EscapeDataString("2026-12-10T10:00:00+02:00")}")).Status);
    }
}

/// <summary>The shop's store, but one entry commits late: it is not readable until a moment after the head was read.</summary>
public sealed class LateEntryStore(IChangeSetStore inner) : IChangeSetStore
{
    public long? Late { get; set; }
    private DateTimeOffset? _visibleAt;
    private bool Hidden(AuditEntry e) => e.Seq == Late && (_visibleAt is not { } at || DateTimeOffset.UtcNow < at);
    /// <summary>Someone writes right after the head was read: past the snapshot.</summary>
    public Func<IChangeSetStore, Task>? AfterHead { get; set; }

    public async Task<long> GetAuditHeadAsync(CancellationToken ct)
    {
        _visibleAt ??= DateTimeOffset.UtcNow.AddMilliseconds(400);
        var head = await inner.GetAuditHeadAsync(ct);
        if (AfterHead is { } write) { AfterHead = null; await write(inner); }
        return head;
    }
    public async Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) => (await inner.GetAuditPageAsync(q, ct)).Where(e => !Hidden(e)).ToList();
    public Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.InsertAsync(c, a, e, ct);
    public Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long v, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct) => inner.TryInsertWithAsync(c, a, e, o, v, oa, oe, ct);
    public Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.TryUpdateAsync(n, v, a, e, ct);
    public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
    public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => inner.ListAsync(s, l, ct);
    public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) => inner.ListPageAsync(q, ct);
    public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => inner.ListDueAsync(now, l, ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => inner.GetAuditAsync(id, ct);
    public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long after, int l, CancellationToken ct) => inner.GetAuditAfterAsync(after, l, ct);
    public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long after, CancellationToken ct) => inner.GetEventsAsync(id, after, ct);
}

public class AuditExportGapTests
{
    [Fact]
    public async Task An_entry_that_commits_late_below_the_head_is_in_the_export_and_its_verify()
    {
        await using var shop = new WebShop(b =>
        {
            b.Configuration["Vetoable:Auditors"] = "alex";
            b.Services.Replace(ServiceDescriptor.Singleton<IChangeSetStore>(sp =>
                new LateEntryStore(new EfChangeSetStore<Vetoable.EntityFrameworkCore.Tests.ShopDb>(sp.GetRequiredService<IServiceScopeFactory>()))));
        });
        for (var i = 1; i <= 3; i++)
            await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, "/vetoable/changesets", new { action = "refunds.issue", arguments = new { orderId = 1048, amount = i, reason = "late" } });
        var store = (LateEntryStore)shop.Services.GetRequiredService<IChangeSetStore>();
        store.Late = 2;
        store.AfterHead = inner =>
        {
            var at = DateTimeOffset.UtcNow;
            var cs = new ChangeSet
            {
                Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
                Action = new ActionCall("refunds.issue", "sig", "{}"), Diff = Diff.Empty, Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = at, ExpiresAtUtc = at.AddDays(1),
            };
            return inner.InsertAsync(cs, new AuditDraft(cs.Id, "Proposed", "jordan", at, "{}"), [], default);
        };
        using var res = await shop.Http(shop.Token("alex")).GetAsync("/vetoable/audit/export");
        var lines = (await res.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.Equal([1L, 2L, 3L], lines.SkipLast(1).Select(l => l.GetProperty("seq").GetInt64()));
        Assert.Equal(3, lines[^1].GetProperty("verify").GetProperty("checked").GetInt64());
        Assert.True(lines[^1].GetProperty("verify").GetProperty("intact").GetBoolean());
        Assert.Equal(3, lines[^1].GetProperty("upToSeq").GetInt64()); // seq 4 was written after the head: not in this snapshot
        Assert.Equal(4, await store.GetAuditHeadAsync(default));
    }
}
