// The SQLite cases of tests/Vetoable.Matrix.Tests/ConcurrencyOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>Fails the next N reader commands whose text contains a marker: "the database is down" for one service.</summary>
public sealed class Outage : DbCommandInterceptor
{
    public int FailNext;
    public string Marker = "";
    private void Maybe(DbCommand c)
    {
        if (Marker.Length > 0 && c.CommandText.Contains(Marker, StringComparison.OrdinalIgnoreCase) && Interlocked.Decrement(ref FailNext) >= 0)
            throw new TimeoutException("database unavailable");
    }
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r) { Maybe(c); return r; }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { Maybe(c); return ValueTask.FromResult(r); }
    public override InterceptionResult<int> NonQueryExecuting(DbCommand c, CommandEventData e, InterceptionResult<int> r) { Maybe(c); return r; }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { Maybe(c); return ValueTask.FromResult(r); }
}

public sealed class SlowEmail(Received r) : IVetoableEffectHandler
{
    public string Kind => "email";
    public async Task HandleAsync(OutboxMessage m, CancellationToken ct)
    {
        await Task.Delay(Random.Shared.Next(0, 15), ct);
        r.Ids.Enqueue(m.Id);
    }
}

/// <summary>
/// T6.3 and T6.5 (sprint 2, E6) on every provider: several instances apply, sweep and dispatch at the same time, and the
/// background services survive their database and their handlers failing.
/// </summary>
[Collection("sqlite-db")]
public class ConcurrencyOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private (Shop Shop, MovableClock Clock, Received Got, Outage Outage) Host(Provider p, bool autoApply, bool slow = false)
    {
        var clock = new MovableClock();
        var got = new Received();
        var outage = new Outage();
        var shop = new Shop(autoApply, useDatabase: dbs.Fresh(p), interceptor: outage, extra: s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IVetoableClock>(clock));
            s.AddSingleton(got);
            if (slow) s.AddScoped<IVetoableEffectHandler, SlowEmail>(); else s.AddScoped<IVetoableEffectHandler, EmailHandler>();
            s.AddScoped<IVetoableEventHandler, EventRecorder>();
            s.AddVetoableBackground<ShopDb>(o => { o.MaxAttempts = 5; o.Lease = TimeSpan.FromMinutes(5); });
        });
        return (shop, clock, got, outage);
    }

    private static Task<ChangeSet> ProposeRefund(Shop s, int order = 1049, decimal amount = 5m) =>
        s.Vetoable.ProposeAsync(s.Actions.Call("refunds.issue", new { orderId = order, amount, reason = "x" }), Jordan, InitiatorKind.Human);

    private static VetoableDispatcher<ShopDb> NewDispatcher(Shop s) =>
        new(s.Services.GetRequiredService<IServiceScopeFactory>(), s.Services.GetRequiredService<IVetoableClock>(), s.Services.GetRequiredService<VetoableBackgroundOptions>());

    private static VetoableSweeper NewSweeper(Shop s) =>
        new(s.Services.GetRequiredService<ChangeSetService>(), s.Services.GetRequiredService<IChangeSetStore>(),
            s.Services.GetRequiredService<IVetoableClock>(), s.Services.GetRequiredService<VetoableBackgroundOptions>());

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Eight_parallel_applies_of_one_change_apply_it_once_and_every_caller_gets_the_result(Provider p)
    {
        var (shop, _, _, _) = Host(p, autoApply: false);
        await using var _ = shop;
        var cs = await ProposeRefund(shop);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            try { return (await shop.Vetoable.ApplyAsync(cs.Id, i % 2 == 0 ? Priya : Marcus)).Status.ToString(); }
            catch (ConcurrencyConflictException) { return "conflict"; }
        })));

        Assert.All(results, r => Assert.Equal("Applied", r)); // the race losers get the result, not an error (B30)
        Assert.Equal(5m, shop.Query(db => db.Orders.Single(o => o.Id == 1049).Refunded));
        Assert.Equal(1, shop.Query(db => db.Refunds.Count()));
        Assert.Equal(1, shop.Query(db => db.Set<OutboxRow>().Count(o => o.ChangeSetId == cs.Id && o.Kind == "email")));
        Assert.Equal(1, shop.Query(db => db.Set<AuditRow>().Count(a => a.ChangeSetId == cs.Id && a.Event == "Applied")));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Parallel_approvals_count_each_approver_once_and_auto_apply_runs_once(Provider p)
    {
        var (shop, _, _, _) = Host(p, autoApply: true);
        await using var _ = shop;
        var cs = await ProposeRefund(shop);

        await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(async () =>
        {
            // A lost race is "changed by someone else, reload" (R5): people press again; a duplicate is refused, never counted twice.
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try { await shop.Vetoable.ApproveAsync(cs.Id, i % 2 == 0 ? Priya : Marcus); return; }
                catch (ConcurrencyConflictException) { await Task.Delay(Random.Shared.Next(1, 20)); }
                catch (VetoableException) { return; }
            }
        })));

        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var now = await store.GetAsync(cs.Id, default);
        Assert.Equal(ChangeSetStatus.Applied, now!.Status);
        Assert.Equal(2, now.ApproveCount);
        Assert.Equal(1, shop.Query(db => db.Refunds.Count()));
        Assert.Equal(1, shop.Query(db => db.Set<AuditRow>().Count(a => a.ChangeSetId == cs.Id && a.Event == "Applied")));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Three_sweepers_at_once_expire_each_change_once(Provider p)
    {
        var (shop, clock, _, _) = Host(p, autoApply: false);
        await using var _ = shop;
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++) ids.Add((await ProposeRefund(shop, amount: 1m + i)).Id);
        clock.UtcNow = clock.UtcNow.AddDays(30);

        var sweepers = Enumerable.Range(0, 3).Select(_ => NewSweeper(shop)).ToList();
        await Task.WhenAll(sweepers.Select(s => Task.Run(() => s.SweepOnceAsync(default))));

        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        foreach (var id in ids)
        {
            Assert.Equal(ChangeSetStatus.Expired, (await store.GetAsync(id, default))!.Status);
            Assert.Equal(1, shop.Query(db => db.Set<AuditRow>().Count(a => a.ChangeSetId == id && a.Event == "Expired")));
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Four_dispatchers_in_parallel_deliver_every_row_once_and_each_changes_rows_in_order(Provider p)
    {
        var (shop, _, got, _) = Host(p, autoApply: true, slow: true);
        await using var _ = shop;
        var changes = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var cs = await ProposeRefund(shop, amount: 1m);
            await shop.Vetoable.ApproveAsync(cs.Id, Priya);
            await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
            changes.Add(cs.Id);
        }
        var expected = shop.Query(db => db.Set<OutboxRow>().Select(o => o.Id).ToList());

        var dispatchers = Enumerable.Range(0, 4).Select(_ => NewDispatcher(shop)).ToList();
        await Task.WhenAll(dispatchers.Select(d => Task.Run(async () =>
        {
            for (var round = 0; round < 50; round++)
                if (await d.DispatchOnceAsync(default) == 0 && shop.Query(db => db.Set<OutboxRow>().All(o => o.State != OutboxState.Pending))) break;
        })));

        var delivered = got.Ids.ToList();
        Assert.Equal(expected.Order(), delivered.Order());           // every row ...
        Assert.Equal(delivered.Count, delivered.Distinct().Count()); // ... once
        var positions = shop.Query(db => db.Set<OutboxRow>().ToDictionary(o => o.Id, o => (o.ChangeSetId, o.Position)));
        foreach (var id in changes)
        {
            var mine = delivered.Where(d => positions[d].ChangeSetId == id).Select(d => positions[d].Position).ToList();
            Assert.Equal(mine.Order(), mine); // head-of-line: a change's rows in position order, whoever delivered them
        }
    }

    // ---------- T6.5: failures ----------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_dispatcher_survives_its_database_going_away_and_delivers_after(Provider p)
    {
        var (shop, _, got, outage) = Host(p, autoApply: true);
        await using var _ = shop;
        var cs = await ProposeRefund(shop);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        var dispatcher = NewDispatcher(shop);

        outage.Marker = "Outbox"; // every query of the outbox fails for a while
        outage.FailNext = 3;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var loop = Task.Run(async () =>
        {
            // The hosted loop: a failed round is a failed round, the next one runs (ADR 0005 §3).
            bool Pending() { try { return shop.Query(db => db.Set<OutboxRow>().Any(o => o.ChangeSetId == cs.Id && o.State == OutboxState.Pending)); } catch (Exception) { return true; } }
            while (!stop.IsCancellationRequested && Pending())
            {
                try { await dispatcher.DispatchOnceAsync(stop.Token); }
                catch (Exception) when (!stop.IsCancellationRequested) { } // what HostedLoop does with a failed round
            }
        });
        await loop;
        Assert.False(stop.IsCancellationRequested, "the dispatcher never recovered");
        Assert.Contains(got.Ids, i => i.StartsWith($"{cs.Id:N}:"));
        Assert.Equal(got.Ids.Count, got.Ids.Distinct().Count());
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_timing_out_handler_is_retried_with_backoff_and_poisoned_once_while_others_flow(Provider p)
    {
        var (shop, clock, got, _) = Host(p, autoApply: true);
        await using var _ = shop;
        got.FailEventsLeft = int.MaxValue; // the event subscriber is down for good
        shop.Query(db => { db.Set<OutboxRow>().Add(new OutboxRow { Id = "app:mail", Kind = "email", Description = "x", PayloadJson = "{}" }); return db.SaveChanges(); });
        var cs = await ProposeRefund(shop);
        var dispatcher = NewDispatcher(shop);

        for (var i = 0; i < 12; i++) { await dispatcher.DispatchOnceAsync(default); clock.UtcNow = clock.UtcNow.AddHours(1); }

        Assert.Contains("app:mail", got.Ids); // an app row is not held back by a ChangeSet's failing event (D1)
        var first = shop.Query(db => db.Set<OutboxRow>().Single(o => o.Id == $"{cs.Id}:1"));
        Assert.Equal(OutboxState.Poison, first.State);
        Assert.Equal(5, first.Attempts);
        Assert.Equal("TimeoutException", first.LastError);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_hosts_stop_during_a_delivery_is_not_an_attempt(Provider p)
    {
        var (shop, _, _, _) = Host(p, autoApply: true, slow: true);
        await using var _ = shop;
        shop.Query(db => { db.Set<OutboxRow>().Add(new OutboxRow { Id = "app:mail", Kind = "email", Description = "x", PayloadJson = "{}" }); return db.SaveChanges(); });
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NewDispatcher(shop).DispatchOnceAsync(stop.Token));
        var row = shop.Query(db => db.Set<OutboxRow>().Single(o => o.Id == "app:mail"));
        Assert.Equal(OutboxState.Pending, row.State);
        Assert.Equal(0, row.Attempts);
    }
}
