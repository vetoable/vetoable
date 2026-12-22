using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>Kills the process at the N-th database write: that write and everything after it fail, like a crash.</summary>
public sealed class CrashAt(int n) : DbCommandInterceptor
{
    public int Writes;
    public bool Dead;
    private void Count(DbCommand c)
    {
        if (Dead) throw new IOException("process is dead");
        var sql = c.CommandText.TrimStart();
        if (!(sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
              || sql.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase) || sql.Contains("\nINSERT") || sql.Contains("\nUPDATE"))) return;
        if (++Writes == n) { Dead = true; throw new IOException($"crash at write {n}"); }
    }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { Count(c); return ValueTask.FromResult(r); }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { Count(c); return ValueTask.FromResult(r); }
    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<object> r, CancellationToken ct = default) { Count(c); return ValueTask.FromResult(r); }
}

/// <summary>The commit happens, then the connection "drops" before the answer arrives (A28).</summary>
public sealed class LostCommitAnswer : DbTransactionInterceptor
{
    public bool Armed;
    public override Task TransactionCommittedAsync(DbTransaction t, TransactionEndEventData e, CancellationToken ct = default)
    {
        if (!Armed) return Task.CompletedTask;
        Armed = false;
        throw new IOException("connection lost after commit");
    }
}

/// <summary>Matrix rows the final review found untested: G3, A23, A28, G2 (canary ran), E11 for new rows, A20 (PG rules).</summary>
[Collection("db")]
public class MatrixCompletionTests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private static async Task Flow(Shop shop)
    {
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 20m, reason = "x" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
    }

    /// <summary>G3: the process dies at every write in turn; after a restart (and one sweep) everything is consistent.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_crash_at_any_write_leaves_a_consistent_state_after_restart_G3(Provider p)
    {
        int total;
        {
            var count = new CrashAt(int.MaxValue);
            await using var probe = new Shop(useDatabase: dbs.Fresh(p), interceptor: count);
            count.Writes = 0;
            await Flow(probe);
            total = count.Writes;
        }
        Assert.True(total >= 5, $"only {total} writes counted");

        for (var k = 1; k <= total; k++)
        {
            var use = dbs.Fresh(p);
            await using var seeded = new Shop(useDatabase: use); // the database as the app left it
            var dying = new CrashAt(k);
            await using var run = new Shop(useDatabase: use, interceptor: dying, seed: false);
            try { await Flow(run); } catch (Exception) { /* the process died */ }

            await using var restarted = new Shop(useDatabase: use, seed: false, extra: s => s.AddVetoableBackground<ShopDb>());
            await restarted.Services.GetRequiredService<VetoableSweeper>().SweepOnceAsync(default);
            await AssertConsistent(restarted, k);
        }
    }

    private static async Task AssertConsistent(Shop shop, int k)
    {
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var audit = await store.GetAuditAsync(default);
        var rows = shop.Query(db => db.Set<ChangeSetRow>().Select(r => r.Id).ToList());
        var applied = 0;
        foreach (var id in rows)
        {
            var cs = (await store.GetAsync(id, default))!;
            Assert.True(audit.Count(a => a.ChangeSetId == id) == cs.Version, $"crash at {k}: audit entries != version");
            Assert.True(shop.Query(db => db.Set<OutboxRow>().Count(o => o.ChangeSetId == id && o.Kind == OutboxRow.EventKind)) == cs.Version, $"crash at {k}: events != version");
            Assert.Null(AuditChain.Verify(cs, audit));
            if (cs.Status == ChangeSetStatus.Applied) { applied++; Assert.True(cs.ApproveCount >= cs.RequiredApprovals, $"crash at {k}: applied without approvals"); }
        }
        // The domain changed exactly when a ChangeSet says Applied (R3/R4), never half.
        var refunds = shop.Query(db => db.Refunds.Count());
        var refunded = shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded);
        Assert.True(refunds == applied && refunded == 20m * applied, $"crash at {k}: refunds={refunds} refunded={refunded} applied={applied}");
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task Runs_work_inside_EnableRetryOnFailure_A23(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p, retryOnFailure: true));
        await Flow(shop);
        Assert.Equal(20m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_lost_answer_after_the_apply_commit_still_reports_Applied_A28(Provider p)
    {
        var lost = new LostCommitAnswer();
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p), interceptor: lost);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 20m, reason = "x" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        lost.Armed = true; // the next commit is the apply's: it commits, then the answer is lost
        ChangeSet? result = null;
        try { result = await shop.Vetoable.ApplyAsync(cs.Id); } catch (Exception) { }
        var stored = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default))!;
        Assert.Equal(ChangeSetStatus.Applied, stored.Status); // committed: never marked Failed afterwards
        if (result is not null) Assert.Equal(ChangeSetStatus.Applied, result.Status);
        Assert.Equal(1, shop.Query(db => db.Refunds.Count()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_canary_really_runs_before_the_first_run_G2(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        Assert.Equal(0, shop.Services.GetRequiredService<VetoableHealth>().CanaryRuns);
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human);
        Assert.Equal(1, shop.Services.GetRequiredService<VetoableHealth>().CanaryRuns);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Approvers_are_checked_on_rows_the_change_creates_at_apply_E11(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p), configureVetoable: v =>
            v.AddRowScope<UserRole>(who => who.Id == "priya" ? r => r.UserId != "bob" : r => true));
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "bob", role = "admin" }), Jordan, InitiatorKind.Human);
        // The row it creates is outside Priya's scope: her approval is not accepted (the rule reading uses; before, it was accepted
        // and the apply failed). Someone who sees the row may approve, and the new row is checked again at apply.
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(cs.Id, Priya));
        Assert.Equal(0, shop.Query(db => db.UserRoles.Count()));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Marcus)).Status);
        Assert.Equal(1, shop.Query(db => db.UserRoles.Count()));
    }

    [Fact]
    public async Task PostgreSQL_rules_stop_startup_A20()
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(Provider.Postgres));
        shop.Query(db => db.Database.ExecuteSqlRaw("CREATE RULE keep_orders AS ON DELETE TO \"Orders\" DO INSTEAD NOTHING"));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human));
        Assert.Contains("rule keep_orders", ex.Message);
    }
}
