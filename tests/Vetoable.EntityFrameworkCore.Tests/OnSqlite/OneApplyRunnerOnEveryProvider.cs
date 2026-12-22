// The SQLite cases of tests/Vetoable.Matrix.Tests/OneApplyRunnerOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>What the action did directly, outside the database: one entry per run of the method in Apply mode.</summary>
public sealed class DirectSideEffects
{
    public ConcurrentQueue<Guid> AtApply { get; } = new();

    /// <summary>Runs inside the method at apply, after the side effect: a pause, or a gate the test holds.</summary>
    public Func<int, Task> Inside { get; set; } = _ => Task.CompletedTask;
}

/// <summary>An action with a direct side effect at apply (the recipe's last resort): the thing that must not happen twice.</summary>
public sealed class StampService(ShopDb db, VetoableExecutionContext run, DirectSideEffects effects)
{
    [AgentAction("orders.stamp", Description = "Stamp an order")]
    public async Task Stamp(int orderId, CancellationToken ct)
    {
        if (run.Mode == ExecutionMode.Apply)
        {
            effects.AtApply.Enqueue(run.ChangeSetId!.Value); // "the email went out"
            await effects.Inside(effects.AtApply.Count);
        }
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        order.Status = "Stamped";
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// ADR 0032 on every provider: one runner executes the action's method for a suggestion at a time, across requests, the
/// background apply and instances. A late runner runs nothing; the method runs again only after an attempt that did not finish.
/// </summary>
[Collection("sqlite-db")]
public class OneApplyRunnerOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    /// <summary>The process dies at its N-th write to the database: that write and every command after it fail.</summary>
    private sealed class DiesAt(int n) : DbCommandInterceptor
    {
        public int Writes;
        private bool _dead;
        private void Count(DbCommand c)
        {
            if (_dead) throw new IOException("the process is dead");
            var sql = c.CommandText.TrimStart();
            if (!(sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
                  || sql.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase) || sql.Contains("\nINSERT") || sql.Contains("\nUPDATE"))) return;
            if (++Writes == n) { _dead = true; throw new IOException($"died at write {n}"); }
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { Count(c); return ValueTask.FromResult(r); }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { Count(c); return ValueTask.FromResult(r); }
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<object> r, CancellationToken ct = default) { Count(c); return ValueTask.FromResult(r); }
    }

    private static Shop Instance(Action<DbContextOptionsBuilder> use, DirectSideEffects effects, bool autoApply = true, bool seed = true, IVetoableClock? clock = null,
        IInterceptor? interceptor = null) =>
        new(autoApply, useDatabase: use, seed: seed, interceptor: interceptor, configureVetoable: v => v.AddActions<StampService>(), extra: s =>
        {
            if (clock is not null) s.Replace(ServiceDescriptor.Singleton(clock));
            s.AddSingleton(effects);
            s.AddScoped<StampService>();
            s.AddVetoableBackground<ShopDb>(o => o.Interval = TimeSpan.FromMilliseconds(5)); // the repro's tiny interval: the sweeper looks all the time
        });

    private static Task<ChangeSet> ProposeStamp(Shop s, int order = 1049) =>
        s.Vetoable.ProposeAsync(s.Actions.Call("orders.stamp", new { orderId = order }), Jordan, InitiatorKind.Human);

    private static VetoableSweeper Sweeper(Shop s) => s.Services.GetRequiredService<VetoableSweeper>();

    private static int Applied(Shop s, Guid id) => s.Query(db => db.Set<AuditRow>().Count(a => a.ChangeSetId == id && a.Event == "Applied"));

    /// <summary>The claim itself, as the store keeps it: one statement, one winner, and a new version puts the schedule back.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_claim_is_one_compare_and_swap_in_the_store(Provider p)
    {
        var clock = new MovableClock();
        await using var shop = Instance(dbs.Fresh(p), new DirectSideEffects(), autoApply: false, clock: clock);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var claims = (IApplyClaims)store;
        var cs = await shop.Vetoable.ApproveAsync((await ProposeStamp(shop)).Id, Priya);
        long? Column() => shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).ApplyDueAtTicks);
        var (now, until) = (clock.UtcNow, clock.UtcNow + Lease);

        Assert.False(await claims.TryClaimApplyAsync(cs.Id, cs.Version - 1, now, until, default)); // not the version the runner read
        var taken = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => claims.TryClaimApplyAsync(cs.Id, cs.Version, now, until, default))));
        Assert.Single(taken, t => t); // eight runners, one claim
        Assert.Equal(-until.UtcTicks, Column());
        Assert.Equal(cs.Version, (await store.GetAsync(cs.Id, default))!.Version); // no version moved, no entry written
        Assert.Equal(2, shop.Query(db => db.Set<AuditRow>().Count(a => a.ChangeSetId == cs.Id)));
        Assert.Empty((await AuditVerifier.VerifyAsync(store, cs, default)).Problems); // a verify while it is being applied finds nothing wrong: a claim is not a copy that differs

        Assert.False(await claims.TryClaimApplyAsync(cs.Id, cs.Version, until.AddTicks(-1), until + Lease, default)); // a tick of time left: held
        await claims.ReleaseApplyAsync(cs, until.AddTicks(1), default); // not this claim: left alone
        Assert.Equal(-until.UtcTicks, Column());
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, cs.Version, until, until + Lease, default)); // its time is up: free
        await claims.ReleaseApplyAsync(cs, until + Lease, default);
        Assert.Null(Column()); // back to the schedule: this one waits for a person

        // A write of a new version ends whatever claim there was, and the schedule is listed for the sweeper again.
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, cs.Version, now, until, default));
        var marked = cs with { Version = cs.Version + 1, ApplyRequested = true };
        Assert.True(await store.TryUpdateAsync(marked, cs.Version, new AuditDraft(cs.Id, "ApplyRetryScheduled", "vetoable:system", clock.UtcNow, AuditPayload.Retry(0, "crashed")), [], default));
        Assert.Equal(0, Column());
        Assert.Single(await store.ListDueAsync(now, 10, default));
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, marked.Version, now, until, default));
        Assert.Empty(await store.ListDueAsync(now, 10, default)); // held: the sweeper is not shown it
        Assert.Single(await store.ListDueAsync(until, 10, default)); // the claim ran out: it is due again
    }

    /// <summary>The defect: the sweeper started applying a just-approved suggestion while the approving request was still applying it.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_approving_request_and_the_background_apply_run_the_method_once(Provider p)
    {
        var effects = new DirectSideEffects { Inside = _ => Task.Delay(300) }; // long enough for dozens of sweeps to come by
        await using var shop = Instance(dbs.Fresh(p), effects);
        var sweeper = Sweeper(shop);
        await sweeper.StartAsync(default); // the real hosted loop, every 5 ms
        try
        {
            for (var order = 1048; order <= 1049; order++)
            {
                var cs = await ProposeStamp(shop, order);
                var approved = await Task.Run(() => shop.Vetoable.ApproveAsync(cs.Id, Priya));

                Assert.Equal(ChangeSetStatus.Applied, approved.Status);
                await Task.Delay(400); // a sweep that was looking at it gets to finish (on SQLite a second run would begin only when its wait for the first one's transaction ends)
                Assert.Equal([cs.Id], effects.AtApply.Where(id => id == cs.Id)); // the method ran once in Apply mode
                Assert.Equal(1, Applied(shop, cs.Id));
                Assert.Equal("priya", shop.Query(db => db.Set<AuditRow>().Single(a => a.ChangeSetId == cs.Id && a.Event == "Applied").ActorId)); // the last approver applied it (B28), not the sweeper
                Assert.Equal("Stamped", shop.Query(db => db.Orders.Single(o => o.Id == order).Status));
            }
        }
        finally { await sweeper.StopAsync(default); }
    }

    /// <summary>Two instances of the app on one database: the claim is in the store, so the other instance reads it.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Another_instance_runs_nothing_while_the_first_one_is_applying_and_gets_its_result(Provider p)
    {
        var effects = new DirectSideEffects();
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        effects.Inside = async run => { if (run == 1) { inside.TrySetResult(); await gate.Task; } }; // a second run, if there were one, would not wait
        var use = dbs.Fresh(p);
        await using var first = Instance(use, effects);
        await using var second = Instance(use, effects, seed: false);
        var cs = await ProposeStamp(first);

        var approving = Task.Run(() => first.Vetoable.ApproveAsync(cs.Id, Priya));
        await inside.Task; // the first instance is inside the method

        Assert.Equal(0, await Sweeper(second).SweepOnceAsync(default)); // the other instance's sweeper: nothing to do
        var pressed = Task.Run(() => second.Vetoable.ApplyAsync(cs.Id, Marcus)); // a person presses Apply there: waits, runs nothing
        await Task.Delay(300);
        Assert.False(pressed.IsCompleted);
        Assert.Single(effects.AtApply);

        gate.SetResult();
        Assert.Equal(ChangeSetStatus.Applied, (await approving).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await pressed).Status); // the result of the runner that had it (B30)
        Assert.Equal(0, await Sweeper(second).SweepOnceAsync(default));
        Assert.Single(effects.AtApply);
        Assert.Equal(1, Applied(first, cs.Id));
    }

    /// <summary>Apply pressed many times at once (two people, a double click): one of them runs the method, all get the result.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Eight_people_press_apply_at_once_and_the_method_runs_once(Provider p)
    {
        var effects = new DirectSideEffects { Inside = _ => Task.Delay(100) };
        await using var shop = Instance(dbs.Fresh(p), effects, autoApply: false);
        var cs = await ProposeStamp(shop);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => shop.Vetoable.ApplyAsync(cs.Id, i % 2 == 0 ? Priya : Marcus))));

        Assert.All(results, r => Assert.Equal(ChangeSetStatus.Applied, r.Status));
        Assert.Single(effects.AtApply);
        Assert.Equal(1, Applied(shop, cs.Id));
    }

    /// <summary>
    /// The process dies at every write of the flow in turn. While the dead runner's claim has time left nothing runs the method;
    /// when it has run out, the sweeper applies what was approved - whichever write the process died at.
    /// </summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_crash_at_any_write_is_recovered_once_the_claim_has_run_out(Provider p)
    {
        int total;
        {
            var count = new DiesAt(int.MaxValue);
            await using var probe = Instance(dbs.Fresh(p), new DirectSideEffects(), interceptor: count);
            count.Writes = 0;
            await probe.Vetoable.ApproveAsync((await ProposeStamp(probe)).Id, Priya);
            total = count.Writes;
        }
        Assert.True(total >= 5, $"only {total} writes counted");

        var (recovered, waited) = (0, 0);
        for (var k = 1; k <= total; k++)
        {
            var use = dbs.Fresh(p);
            var clock = new MovableClock();
            var effects = new DirectSideEffects();
            await using var seeded = Instance(use, effects, clock: clock); // the database as the app left it
            await using var dying = Instance(use, effects, seed: false, clock: clock, interceptor: new DiesAt(k));
            try { await dying.Vetoable.ApproveAsync((await ProposeStamp(dying)).Id, Priya); } catch (Exception) { /* the process died */ }
            var ranBeforeTheCrash = effects.AtApply.Count;

            await using var restarted = Instance(use, effects, seed: false, clock: clock);
            var store = restarted.Services.GetRequiredService<IChangeSetStore>();
            if (restarted.Query(db => db.Set<ChangeSetRow>().SingleOrDefault()) is not { } row) continue; // died before the suggestion was stored
            var before = (await store.GetAsync(row.Id, default))!;
            var held = row.ApplyDueAtTicks < 0; // the dead runner's claim

            await Sweeper(restarted).SweepOnceAsync(default);
            if (held)
            {
                // Claimed and not finished: nobody starts a second run beside a runner that may still be alive.
                Assert.True(effects.AtApply.Count == ranBeforeTheCrash, $"crash at {k}: the method ran while the claim was held");
                Assert.True((await store.GetAsync(row.Id, default))!.Status == ChangeSetStatus.Approved, $"crash at {k}: moved while the claim was held");
                waited++;
            }

            clock.UtcNow += Lease + TimeSpan.FromSeconds(1);
            await Sweeper(restarted).SweepOnceAsync(default);
            var after = (await store.GetAsync(row.Id, default))!;
            if (before.Status == ChangeSetStatus.Pending) { Assert.True(after.Status == ChangeSetStatus.Pending, $"crash at {k}: a pending suggestion moved"); continue; }
            Assert.True(after.Status == ChangeSetStatus.Applied, $"crash at {k}: {after.Status} after recovery");
            Assert.True(Applied(restarted, row.Id) == 1, $"crash at {k}: applied entries");
            Assert.True(restarted.Query(db => db.Orders.Single(o => o.Id == 1049).Status) == "Stamped", $"crash at {k}: the order");
            // At least once: once more than before the crash when the recovery ran it, and never more than that.
            Assert.True(effects.AtApply.Count - ranBeforeTheCrash == (before.Status == ChangeSetStatus.Applied ? 0 : 1), $"crash at {k}: ran {effects.AtApply.Count - ranBeforeTheCrash} more times");
            if (before.Status != ChangeSetStatus.Applied) recovered++;
        }
        Assert.True(recovered >= 2 && waited >= 2, $"recovered {recovered}, waited {waited}"); // the crashes in the middle of an apply were really made
    }

    /// <summary>
    /// The written at-least-once case: a runner that is still going when its claim runs out. The method then runs a second time;
    /// the rows are still applied once.
    /// </summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_runner_slower_than_its_claim_can_see_the_method_run_again_and_the_rows_are_applied_once(Provider p)
    {
        var effects = new DirectSideEffects();
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        effects.Inside = async run => { if (run == 1) { inside.TrySetResult(); await gate.Task; } };
        var clock = new MovableClock();
        await using var shop = Instance(dbs.Fresh(p), effects, clock: clock);
        var cs = await ProposeStamp(shop);

        var slow = Task.Run(() => shop.Vetoable.ApproveAsync(cs.Id, Priya));
        await inside.Task;
        Assert.Equal(0, await Sweeper(shop).SweepOnceAsync(default)); // the claim holds: nothing
        clock.UtcNow += Lease + TimeSpan.FromSeconds(1); // ... and now it has run out, with the runner still inside

        var takeover = Task.Run(() => Sweeper(shop).SweepOnceAsync(default));
        await Task.WhenAny(takeover, Task.Delay(500)); // on SQLite the second run waits for the first one's transaction
        gate.SetResult();
        await Task.WhenAll(slow.ContinueWith(_ => { }), takeover.ContinueWith(_ => { }));
        await Sweeper(shop).SweepOnceAsync(default);

        Assert.Equal(ChangeSetStatus.Applied, (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default))!.Status);
        Assert.Equal(1, Applied(shop, cs.Id));
        // The direct side effect happened twice: the limit, written in docs/limits.md. Not on SQLite: its one writer at a time
        // keeps the second runner's claim waiting until the first one's transaction has ended, and then there is nothing left to apply.
        Assert.Equal(p == Provider.Sqlite ? 1 : 2, effects.AtApply.Count);
    }

    /// <summary>An attempt that ends without a write of its own gives the claim back: the next apply does not wait for it to run out.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_cancelled_apply_gives_its_claim_back_and_the_next_one_runs_at_once(Provider p)
    {
        var effects = new DirectSideEffects();
        using var cancel = new CancellationTokenSource();
        effects.Inside = run => { if (run == 1) { cancel.Cancel(); cancel.Token.ThrowIfCancellationRequested(); } return Task.CompletedTask; };
        await using var shop = Instance(dbs.Fresh(p), effects, autoApply: false, clock: new MovableClock());
        var cs = await ProposeStamp(shop);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shop.Vetoable.ApplyAsync(cs.Id, Priya, cancel.Token));
        Assert.Null(shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).ApplyDueAtTicks)); // given back: as it was before the press

        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApplyAsync(cs.Id, Priya)).Status);
        Assert.Equal(2, effects.AtApply.Count); // the cancelled attempt had run the method: an attempt that did not finish
    }

    /// <summary>A failure that passes is one attempt, as before: the write that schedules the next one ends the claim, and the sweeper tries again when it is due.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_failed_attempt_is_tried_again_when_it_is_due_not_when_the_claim_would_have_run_out(Provider p)
    {
        var effects = new DirectSideEffects { Inside = run => run == 1 ? throw new TimeoutException("the database is busy") : Task.CompletedTask };
        var clock = new MovableClock();
        await using var shop = Instance(dbs.Fresh(p), effects, clock: clock);
        var cs = await ProposeStamp(shop);

        await Assert.ThrowsAsync<VetoableTransientException>(() => shop.Vetoable.ApproveAsync(cs.Id, Priya));
        var row = shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id));
        Assert.True(row.ApplyDueAtTicks > 0); // the schedule again: the next attempt's time, not a claim
        Assert.Equal(0, await Sweeper(shop).SweepOnceAsync(default)); // not due yet

        clock.UtcNow += TimeSpan.FromSeconds(3); // the first wait is 2 seconds: far less than the claim's 2 minutes
        Assert.Equal(1, await Sweeper(shop).SweepOnceAsync(default));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default))!.Status);
        Assert.Equal(2, effects.AtApply.Count);
    }

    /// <summary>
    /// Review of #151, 1: the sweeper of another instance met an error of its own on a suggestion a runner is applying. Its
    /// "count an attempt" write would move the version, end the runner's claim and make the runner lose its last write - and
    /// the method would run again at the retry. It writes nothing while the claim holds.
    /// </summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_sweepers_own_failure_writes_no_attempt_while_another_runner_is_inside_the_method(Provider p)
    {
        var effects = new DirectSideEffects();
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        effects.Inside = async run => { if (run == 1) { inside.TrySetResult(); await gate.Task; } };
        var use = dbs.Fresh(p);
        await using var first = Instance(use, effects);
        await using var second = Instance(use, effects, seed: false);
        var cs = await ProposeStamp(first);
        var approving = Task.Run(() => first.Vetoable.ApproveAsync(cs.Id, Priya));
        await inside.Task;
        var store = second.Services.GetRequiredService<IChangeSetStore>();
        var held = (await store.GetAsync(cs.Id, default))!;
        var claim = second.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).ApplyDueAtTicks);

        // What the other instance's sweeper does when its own check of this suggestion throws (a user directory that is down).
        var after = await second.Vetoable.RecordFailedAttemptAsync(cs.Id, new InvalidOperationException("the user directory is down"));

        Assert.Equal((held.Version, 0), (after.Version, after.Attempts)); // nothing written
        Assert.Equal(claim, second.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).ApplyDueAtTicks)); // the runner's claim is still its own
        gate.SetResult();
        Assert.Equal(ChangeSetStatus.Applied, (await approving).Status); // ... so it did not lose its last write
        await Sweeper(second).SweepOnceAsync(default);
        Assert.Single(effects.AtApply);
        Assert.DoesNotContain(await store.GetAuditAsync(cs.Id, default), e => e.Event == "ApplyRetryScheduled");

        // With nobody applying it, the same failure is one attempt, as before (W1).
        var other = await ProposeStamp(first, 1048);
        effects.Inside = _ => throw new TimeoutException("busy");
        await Assert.ThrowsAsync<VetoableTransientException>(() => first.Vetoable.ApproveAsync(other.Id, Priya));
        Assert.Equal(2, (await second.Vetoable.RecordFailedAttemptAsync(other.Id, new InvalidOperationException("down"))).Attempts);
    }

    /// <summary>
    /// Review of #151, 4 and 5: a person's apply died in the middle (auto-apply off). Until the dead runner's claim runs out, a
    /// press on Apply waits and then says why nothing happened and when to press again; the sweeper leaves the suggestion to
    /// people, and is not shown it again every round.
    /// </summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_persons_apply_that_died_says_when_to_press_again_and_is_left_to_people(Provider p)
    {
        var effects = new DirectSideEffects();
        var clock = new MovableClock();
        await using var shop = Instance(dbs.Fresh(p), effects, autoApply: false, clock: clock);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var cs = await shop.Vetoable.ApproveAsync((await ProposeStamp(shop)).Id, Priya);
        Assert.True(await ((IApplyClaims)store).TryClaimApplyAsync(cs.Id, cs.Version, clock.UtcNow, clock.UtcNow + Lease, default)); // the runner that then died
        long? Column() => shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).ApplyDueAtTicks);

        shop.Vetoable.ApplyWait = TimeSpan.FromMilliseconds(150);
        var pressed = await shop.Vetoable.ApplyAsync(cs.Id, Marcus);
        Assert.Equal((ChangeSetStatus.Approved, cs.Version), (pressed.Status, pressed.Version));
        Assert.Equal("This is being applied right now, so nothing was started a second time. If it still says approved in about 2 minutes, press Apply again.", pressed.StatusReason);
        Assert.Equal("being-applied", StatusReasons.Of(pressed)!.Value.Code);
        Assert.Null((await store.GetAsync(cs.Id, default))!.StatusReason); // said on the answer, never stored
        Assert.Empty(effects.AtApply);
        Assert.Equal(0, await Sweeper(shop).SweepOnceAsync(default));

        clock.UtcNow += Lease + TimeSpan.FromSeconds(1); // the claim has run out
        Assert.Empty(await store.ListDueAsync(clock.UtcNow, 10, default)); // waits for a person: nothing for the sweeper
        Assert.Equal(0, await Sweeper(shop).SweepOnceAsync(default));
        Assert.Null(Column()); // and what the dead runner left is gone, so it is not found again every round
        Assert.Equal(ChangeSetStatus.Approved, (await store.GetAsync(cs.Id, default))!.Status);
        Assert.Empty(effects.AtApply);

        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApplyAsync(cs.Id, Marcus)).Status);
        Assert.Single(effects.AtApply);
    }

    /// <summary>
    /// Review of #151, 7: a question asked while a runner is inside the method. A question moves no version, so the claim
    /// stays; where the apply loses its last write to it (ADR 0023) it runs again under a claim of its own. Applied once.
    /// </summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_question_asked_while_it_is_being_applied_leaves_the_claim_and_one_applied_change(Provider p)
    {
        var effects = new DirectSideEffects();
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        effects.Inside = async _ => { inside.TrySetResult(); await Task.Delay(300); };
        await using var shop = Instance(dbs.Fresh(p), effects);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var cs = await ProposeStamp(shop);
        var approving = Task.Run(() => shop.Vetoable.ApproveAsync(cs.Id, Priya));
        await inside.Task;
        var claim = shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).ApplyDueAtTicks);
        Assert.True(claim < 0);

        var q = new Question { Id = Guid.NewGuid(), ChangeSetId = cs.Id, AskedBy = "marcus", AskedAtUtc = DateTimeOffset.UtcNow, StatusAtAsk = ChangeSetStatus.Approved, Text = "why?" };
        var asking = Task.Run(() => shop.Services.GetRequiredService<IQuestionStore>().AskAsync(q, new AuditDraft(cs.Id, QuestionAudit.Asked, "marcus", q.AskedAtUtc, $"{{\"questionId\":\"{q.Id}\"}}"), default));
        var sweeps = 0;
        while (!approving.IsCompleted) { sweeps += await Sweeper(shop).SweepOnceAsync(default); await Task.Delay(20); } // the sweeper keeps looking all the while

        Assert.Equal(ChangeSetStatus.Applied, (await approving).Status);
        Assert.True((await asking).Inserted);
        Assert.Equal(0, sweeps); // never free for the sweeper: the runner keeps its claim from one try to the next
        Assert.Equal("priya", shop.Query(db => db.Set<AuditRow>().Single(a => a.ChangeSetId == cs.Id && a.Event == "Applied").ActorId));
        Assert.Equal(1, Applied(shop, cs.Id));
        Assert.InRange(effects.AtApply.Count, 1, RaceRetry.Attempts); // run again only where the apply lost its last write to the question
        var chain = await store.GetAuditAsync(cs.Id, default);
        Assert.Contains(chain, e => e.Event == QuestionAudit.Asked);
        Assert.True(AuditVerifier.Verify((await store.GetAsync(cs.Id, default))!, chain).Intact);
        Assert.Null(shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).ApplyDueAtTicks));
    }

    /// <summary>
    /// Review of #151, 7: the suggestion's time to live ends while a runner is inside the method. Whichever write lands first
    /// decides; the method is not run a second time either way, and the rows follow the status.
    /// </summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_suggestion_that_expires_while_it_is_being_applied_is_not_run_again(Provider p)
    {
        var effects = new DirectSideEffects();
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        effects.Inside = async run => { if (run == 1) { inside.TrySetResult(); await gate.Task; } };
        var clock = new MovableClock();
        await using var shop = Instance(dbs.Fresh(p), effects, clock: clock);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var cs = await ProposeStamp(shop);
        var approving = Task.Run(() => shop.Vetoable.ApproveAsync(cs.Id, Priya));
        await inside.Task;

        clock.UtcNow = cs.ExpiresAtUtc.AddSeconds(1); // past its time to live, with the runner still inside
        var sweeping = Task.Run(() => Sweeper(shop).SweepOnceAsync(default));
        await Task.WhenAny(sweeping, Task.Delay(500)); // on SQLite the sweeper's write waits for the runner's transaction
        gate.SetResult();
        await Task.WhenAll(approving.ContinueWith(_ => { }), sweeping.ContinueWith(_ => { }));
        await Sweeper(shop).SweepOnceAsync(default);

        var end = (await store.GetAsync(cs.Id, default))!;
        Assert.Contains(end.Status, new[] { ChangeSetStatus.Expired, ChangeSetStatus.Applied });
        Assert.Equal(p == Provider.Sqlite ? ChangeSetStatus.Applied : ChangeSetStatus.Expired, end.Status); // SQLite: the runner's transaction was first
        Assert.Single(effects.AtApply); // run once, whatever became of it
        Assert.Equal(end.Status == ChangeSetStatus.Applied ? 1 : 0, Applied(shop, cs.Id));
        Assert.Equal(end.Status == ChangeSetStatus.Applied ? "Stamped" : "Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1049).Status));
        Assert.True(AuditVerifier.Verify(end, await store.GetAuditAsync(cs.Id, default)).Intact);
    }

    /// <summary>
    /// Review of #151, round 2, 2: a value in the column that no time can be made of (a row edited by hand). It is no claim -
    /// and never an exception: one such row must not fail every round of the sweeper.
    /// </summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_value_no_time_can_be_made_of_is_no_claim_and_does_not_stop_the_sweeper(Provider p)
    {
        var effects = new DirectSideEffects();
        var clock = new MovableClock();
        await using var shop = Instance(dbs.Fresh(p), effects, clock: clock);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        effects.Inside = run => run <= 2 ? throw new TimeoutException("busy") : Task.CompletedTask; // the first try of each of the two
        var cs = await ProposeStamp(shop);
        await Assert.ThrowsAsync<VetoableTransientException>(() => shop.Vetoable.ApproveAsync(cs.Id, Priya)); // approved, a retry scheduled
        var other = await ProposeStamp(shop, 1048);
        await Assert.ThrowsAsync<VetoableTransientException>(() => shop.Vetoable.ApproveAsync(other.Id, Priya));
        clock.UtcNow += TimeSpan.FromSeconds(3);

        foreach (var garbage in new[] { long.MinValue, long.MinValue + 1, -DateTimeOffset.MaxValue.UtcTicks - 1 })
        {
            shop.Query(db => db.Set<ChangeSetRow>().Where(r => r.Id == cs.Id).ExecuteUpdate(u => u.SetProperty(r => r.ApplyDueAtTicks, (long?)garbage)));
            Assert.Null(await ((IApplyClaims)store).GetApplyHeldUntilAsync(cs.Id, clock.UtcNow, default));
            await AuditVerifier.VerifyAsync(store, (await store.GetAsync(cs.Id, default))!, default); // a verify reads it without throwing
            Assert.Equal(2, (await store.ListDueAsync(clock.UtcNow, 10, default)).Count); // listed with the other one, not thrown at
            Assert.True(shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).ApplyDueAtTicks) >= 0); // and put back to its schedule
        }
        shop.Query(db => db.Set<ChangeSetRow>().Where(r => r.Id == cs.Id).ExecuteUpdate(u => u.SetProperty(r => r.ApplyDueAtTicks, (long?)long.MinValue)));
        Assert.Equal(2, await Sweeper(shop).SweepOnceAsync(default)); // the round goes through: both are applied
        Assert.Equal(ChangeSetStatus.Applied, (await store.GetAsync(cs.Id, default))!.Status);
        Assert.Equal(ChangeSetStatus.Applied, (await store.GetAsync(other.Id, default))!.Status);
    }

    /// <summary>A store that wraps the built-in one and forgets the claims: what Vetoable must say out loud (review of #151, 3).</summary>
    private sealed class ForgetsClaims(IChangeSetStore inner) : IChangeSetStore
    {
        public string SourceId => inner.SourceId;
        public Task InsertAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct) => inner.InsertAsync(changeSet, audit, events, ct);
        public Task<bool> TryUpdateAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct) => inner.TryUpdateAsync(next, expectedVersion, audit, events, ct);
        public Task<bool> TryInsertWithAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, ChangeSet other, long otherExpectedVersion, AuditDraft otherAudit, IReadOnlyList<ChangeSetEvent> otherEvents, CancellationToken ct) =>
            inner.TryInsertWithAsync(changeSet, audit, events, other, otherExpectedVersion, otherAudit, otherEvents, ct);
        public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> statuses, int limit, CancellationToken ct) => inner.ListAsync(statuses, limit, ct);
        public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery query, CancellationToken ct) => inner.ListPageAsync(query, ct);
        public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken ct) => inner.ListDueAsync(now, limit, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid changeSetId, CancellationToken ct) => inner.GetAuditAsync(changeSetId, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery query, CancellationToken ct) => inner.GetAuditPageAsync(query, ct);
        public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
        public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long afterSeq, int limit, CancellationToken ct) => inner.GetAuditAfterAsync(afterSeq, limit, ct);
        public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid changeSetId, long afterVersion, CancellationToken ct) => inner.GetEventsAsync(changeSetId, afterVersion, ct);
    }

    /// <summary>
    /// Review of #151, 3: with a store that keeps no claims the apply works as before this ADR - and Vetoable says so at startup,
    /// because nothing else would show that the promise is off.
    /// </summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_store_that_keeps_no_claims_still_applies_and_is_named_at_startup(Provider p)
    {
        var effects = new DirectSideEffects();
        await using var shop = new Shop(useDatabase: dbs.Fresh(p), configureVetoable: v => v.AddActions<StampService>(), extra: s =>
        {
            s.AddSingleton(effects);
            s.AddScoped<StampService>();
            var real = s.Last(d => d.ServiceType == typeof(IChangeSetStore));
            s.Replace(ServiceDescriptor.Singleton<IChangeSetStore>(sp => new ForgetsClaims((IChangeSetStore)(real.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, real.ImplementationType!)))));
            s.AddVetoableBackground<ShopDb>();
        });
        var health = shop.Services.GetRequiredService<VetoableHealth>();
        Assert.DoesNotContain(health.Warnings, w => w.Contains("IApplyClaims"));
        var sweeper = Sweeper(shop); // background work starts: the store is looked at
        Assert.Contains(health.Warnings, w => w.Contains("ForgetsClaims") && w.Contains("does not implement IApplyClaims") && w.Contains("can run twice"));

        var cs = await ProposeStamp(shop);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status); // no claim, no wait: as before
        Assert.Null(shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).ApplyDueAtTicks));
        Assert.Equal(0, await sweeper.SweepOnceAsync(default));
        Assert.Single(effects.AtApply);

        await using var whole = Instance(dbs.Fresh(p), new DirectSideEffects());
        _ = Sweeper(whole);
        Assert.DoesNotContain(whole.Services.GetRequiredService<VetoableHealth>().Warnings, w => w.Contains("IApplyClaims")); // the built-in store: nothing to say
    }
}
