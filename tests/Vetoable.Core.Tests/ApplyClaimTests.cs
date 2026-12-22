namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0032 in the core, on the memory store: one runner executes the action's method for a suggestion at a time; a late runner
/// runs nothing; the method runs again only after an attempt that did not finish.
/// </summary>
public class ApplyClaimTests
{
    private static readonly TimeSpan Lease = new VetoableOptions().ApplyLease;

    private static async Task<(Harness H, ChangeSet Cs)> Approved(bool autoApply = false)
    {
        var h = new Harness(autoApply);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        if (!autoApply) cs = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        return (h, cs);
    }

    /// <summary>A gate inside the first run of the method: the test decides when it ends.</summary>
    private static (Task Inside, TaskCompletionSource Gate) HoldFirstRun(Harness h)
    {
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Domain.InsideApply = async (run, ct) => { if (run == 1) { inside.TrySetResult(); await gate.Task.WaitAsync(ct); } };
        return (inside.Task, gate);
    }

    [Fact]
    public async Task A_caller_that_comes_while_it_is_being_applied_runs_nothing_and_gets_the_result()
    {
        var (h, cs) = await Approved();
        var (inside, gate) = HoldFirstRun(h);
        var first = Task.Run(() => h.Service.ApplyAsync(cs.Id, Harness.Priya));
        await inside;

        var late = Task.Run(() => h.Service.ApplyAsync(cs.Id, Harness.Marcus));
        await Task.Delay(150);
        Assert.False(late.IsCompleted); // waiting for the runner that has it
        Assert.Equal(1, h.Domain.ApplyRuns);

        gate.SetResult();
        Assert.Equal(ChangeSetStatus.Applied, (await first).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await late).Status);
        Assert.Equal(1, h.Domain.ApplyRuns);
        Assert.Equal("priya", (await h.Store.GetAuditAsync(default)).Single(a => a.Event == "Applied").ActorId);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task The_sweepers_apply_does_not_wait_and_a_caller_stops_waiting_after_a_while()
    {
        var (h, cs) = await Approved();
        var (inside, gate) = HoldFirstRun(h);
        var first = Task.Run(() => h.Service.ApplyAsync(cs.Id, Harness.Priya));
        await inside;

        Assert.Equal(ChangeSetStatus.Approved, (await h.Service.ApplyUnlessHeldAsync(cs.Id)).Status); // at once, nothing run
        Assert.Empty(await h.Store.ListDueAsync(h.Clock.UtcNow, 10, default)); // and the sweeper is not even shown it

        h.Service.ApplyWait = TimeSpan.FromMilliseconds(120);
        var answer = await h.Service.ApplyAsync(cs.Id, Harness.Marcus);
        Assert.Equal((ChangeSetStatus.Approved, cs.Version), (answer.Status, answer.Version)); // "still approved": nothing moved, nothing run
        // ... and it says why, and when to press again, on the answer only (review of #151, 4).
        Assert.Equal("This is being applied right now, so nothing was started a second time. If it still says approved in about 2 minutes, press Apply again.", answer.StatusReason);
        Assert.Equal("being-applied", StatusReasons.Of(answer)!.Value.Code);
        Assert.Null((await h.Store.GetAsync(cs.Id, default))!.StatusReason);
        Assert.Equal(1, h.Domain.ApplyRuns);

        gate.SetResult();
        Assert.Equal(ChangeSetStatus.Applied, (await first).Status);
    }

    [Fact]
    public async Task The_approval_that_applies_at_once_holds_the_apply_from_its_own_write()
    {
        var h = new Harness(autoApply: true);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        var (inside, gate) = HoldFirstRun(h);
        var approving = Task.Run(() => h.Service.ApproveAsync(cs.Id, Harness.Priya));
        await inside;

        // Approved, apply requested, due at once - and not listed: the claim came with the write that made it Approved.
        var now = (await h.Store.GetAsync(cs.Id, default))!;
        Assert.Equal((ChangeSetStatus.Approved, true), (now.Status, now.ApplyRequested));
        Assert.Empty(await h.Store.ListDueAsync(h.Clock.UtcNow, 10, default));
        Assert.False(await h.Store.TryClaimApplyAsync(cs.Id, now.Version, h.Clock.UtcNow, h.Clock.UtcNow + Lease, default));

        gate.SetResult();
        Assert.Equal(ChangeSetStatus.Applied, (await approving).Status);
        Assert.Equal(1, h.Domain.ApplyRuns);
    }

    [Fact]
    public async Task A_claim_whose_time_is_up_is_free_for_the_next_runner()
    {
        var (h, cs) = await Approved();
        Assert.True(await h.Store.TryClaimApplyAsync(cs.Id, cs.Version, h.Clock.UtcNow, h.Clock.UtcNow + Lease, default)); // a runner that then died

        h.Service.ApplyWait = TimeSpan.FromMilliseconds(60);
        Assert.Equal(ChangeSetStatus.Approved, (await h.Service.ApplyAsync(cs.Id, Harness.Priya)).Status);
        Assert.Equal(0, h.Domain.ApplyRuns);

        h.Clock.UtcNow += Lease; // exactly at its end the claim no longer holds
        Assert.Equal(ChangeSetStatus.Applied, (await h.Service.ApplyAsync(cs.Id, Harness.Priya)).Status);
        Assert.Equal(1, h.Domain.ApplyRuns);
    }

    [Fact]
    public async Task An_attempt_that_fails_for_a_passing_reason_ends_its_claim_with_the_retry_it_schedules()
    {
        var (h, cs) = await Approved();
        h.Domain.TransientFailuresLeft = 1;
        await Assert.ThrowsAsync<VetoableTransientException>(() => h.Service.ApplyAsync(cs.Id, Harness.Priya));

        var retry = (await h.Store.GetAsync(cs.Id, default))!;
        Assert.Equal(1, retry.Attempts);
        // Not held: a person may press Apply again at once, as before, and the sweeper gets it when the next attempt is due.
        Assert.Equal(ChangeSetStatus.Applied, (await h.Service.ApplyAsync(cs.Id, Harness.Priya)).Status);
        Assert.Equal(2, h.Domain.ApplyRuns); // run again after an attempt that did not finish: the written at-least-once case
    }

    [Fact]
    public async Task A_cancelled_attempt_gives_its_claim_back()
    {
        var (h, cs) = await Approved();
        using var cancel = new CancellationTokenSource();
        h.Domain.InsideApply = (run, ct) => { if (run == 1) { cancel.Cancel(); ct.ThrowIfCancellationRequested(); } return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Service.ApplyAsync(cs.Id, Harness.Priya, cancel.Token));

        Assert.True(await h.Store.TryClaimApplyAsync(cs.Id, cs.Version, h.Clock.UtcNow, h.Clock.UtcNow + Lease, default)); // free again, with the clock where it was
    }

    [Fact]
    public async Task The_stores_claim_is_a_compare_and_swap()
    {
        var (h, cs) = await Approved();
        var (now, until) = (h.Clock.UtcNow, h.Clock.UtcNow + Lease);

        Assert.False(await h.Store.TryClaimApplyAsync(cs.Id, cs.Version - 1, now, until, default)); // not the version the runner read
        Assert.False(await h.Store.TryClaimApplyAsync(Guid.NewGuid(), 1, now, until, default));
        var taken = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => h.Store.TryClaimApplyAsync(cs.Id, cs.Version, now, until, default))));
        Assert.Single(taken, t => t);

        await h.Store.ReleaseApplyAsync(cs, until.AddTicks(1), default); // somebody else's claim: left alone
        Assert.False(await h.Store.TryClaimApplyAsync(cs.Id, cs.Version, now, until, default));
        await h.Store.ReleaseApplyAsync(cs, until, default);
        Assert.True(await h.Store.TryClaimApplyAsync(cs.Id, cs.Version, now, until, default));

        // A write of a new version ends the claim; a suggestion that is no longer Approved cannot be claimed.
        var pending = await h.Service.ProposeAsync(h.Domain.Refund(2, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        Assert.False(await h.Store.TryClaimApplyAsync(pending.Id, pending.Version, now, until, default));
        Assert.Equal(ChangeSetStatus.Expired, (await ExpireAsync(h, cs)).Status);
        Assert.False(await h.Store.TryClaimApplyAsync(cs.Id, cs.Version + 1, h.Clock.UtcNow, h.Clock.UtcNow + Lease, default));
    }

    /// <summary>A store that wraps the memory store and passes the claims through, with a fault or two of the test's making.</summary>
    private sealed class Wrapped(InMemoryChangeSetStore inner) : IChangeSetStore, IApplyClaims
    {
        public Func<Task>? OnGet;
        public Func<Task>? OnClaim;
        public Task InsertAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct) => inner.InsertAsync(changeSet, audit, events, ct);
        public Func<ChangeSet, Task>? OnUpdate;
        public async Task<bool> TryUpdateAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct) { if (OnUpdate is { } fault) await fault(next); return await inner.TryUpdateAsync(next, expectedVersion, audit, events, ct); }
        public Task<bool> TryInsertWithAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, ChangeSet other, long otherExpectedVersion, AuditDraft otherAudit, IReadOnlyList<ChangeSetEvent> otherEvents, CancellationToken ct) =>
            inner.TryInsertWithAsync(changeSet, audit, events, other, otherExpectedVersion, otherAudit, otherEvents, ct);
        public async Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) { if (OnGet is { } fault) await fault(); return await inner.GetAsync(id, ct); }
        public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> statuses, int limit, CancellationToken ct) => inner.ListAsync(statuses, limit, ct);
        public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery query, CancellationToken ct) => inner.ListPageAsync(query, ct);
        public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken ct) => inner.ListDueAsync(now, limit, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid changeSetId, CancellationToken ct) => inner.GetAuditAsync(changeSetId, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery query, CancellationToken ct) => inner.GetAuditPageAsync(query, ct);
        public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
        public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long afterSeq, int limit, CancellationToken ct) => inner.GetAuditAfterAsync(afterSeq, limit, ct);
        public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid changeSetId, long afterVersion, CancellationToken ct) => inner.GetEventsAsync(changeSetId, afterVersion, ct);
        public async Task<bool> TryClaimApplyAsync(Guid id, long version, DateTimeOffset nowUtc, DateTimeOffset untilUtc, CancellationToken ct) { if (OnClaim is { } fault) await fault(); return await inner.TryClaimApplyAsync(id, version, nowUtc, untilUtc, ct); }
        public bool ApprovalClaimed;
        public async Task<bool> TryUpdateAndClaimApplyAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, DateTimeOffset untilUtc, CancellationToken ct) =>
            ApprovalClaimed = await inner.TryUpdateAndClaimApplyAsync(next, expectedVersion, audit, events, untilUtc, ct);
        public Task ReleaseApplyAsync(ChangeSet changeSet, DateTimeOffset untilUtc, CancellationToken ct) => inner.ReleaseApplyAsync(changeSet, untilUtc, ct);
        public Func<Task>? OnHeld;
        public async Task<DateTimeOffset?> GetApplyHeldUntilAsync(Guid id, DateTimeOffset nowUtc, CancellationToken ct) { if (OnHeld is { } fault) await fault(); return await inner.GetApplyHeldUntilAsync(id, nowUtc, ct); }
    }

    /// <summary>What SQLite says when its one writer is busy: the database's "you lost this race".</summary>
    private sealed class Busy() : System.Data.Common.DbException("database is locked") { public int SqliteErrorCode => 5; }

    /// <summary>
    /// Review of #151, round 2, 1: a try that lost its last write to a question keeps its claim for the next try - but not a
    /// claim whose time ran out during that try. Another runner may have taken the suggestion by then; the next try must not
    /// enter the method beside it under a claim that no longer holds.
    /// </summary>
    [Fact]
    public async Task A_retry_does_not_start_under_a_carried_claim_that_has_run_out()
    {
        var memory = new InMemoryChangeSetStore();
        var store = new Wrapped(memory);
        var (service, domain, clock) = Over(store, autoApply: false);
        var cs = await service.ProposeAsync(domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        cs = await service.ApproveAsync(cs.Id, Harness.Priya);

        domain.InsideApply = (run, _) => { if (run == 1) clock.UtcNow += Lease + TimeSpan.FromSeconds(1); return Task.CompletedTask; }; // slower than its claim
        var lost = 0;
        store.OnUpdate = async next =>
        {
            if (next.Status != ChangeSetStatus.Applied || lost++ > 0) return;
            // ... and at its last write it loses the row. By now its claim has run out, and the sweeper takes the suggestion.
            Assert.True(await memory.TryClaimApplyAsync(cs.Id, cs.Version, clock.UtcNow, clock.UtcNow + Lease, default));
            throw new Busy();
        };

        service.ApplyWait = TimeSpan.FromMilliseconds(80);
        var answer = await service.ApplyAsync(cs.Id, Harness.Priya);

        Assert.Equal(1, domain.ApplyRuns); // the second try did not enter the method beside the runner that has it now
        Assert.Equal(ChangeSetStatus.Approved, answer.Status);
        Assert.Equal("being-applied", StatusReasons.Of(answer)!.Value.Code);
        Assert.Equal(clock.UtcNow + Lease, await memory.GetApplyHeldUntilAsync(cs.Id, clock.UtcNow, default)); // the other runner's claim: not released by the one that lost
    }

    /// <summary>The same try with its claim still holding goes on under it (what the claim is carried for).</summary>
    [Fact]
    public async Task A_retry_goes_on_under_a_carried_claim_that_still_holds()
    {
        var memory = new InMemoryChangeSetStore();
        var store = new Wrapped(memory);
        var (service, domain, clock) = Over(store, autoApply: false);
        var cs = await service.ProposeAsync(domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        cs = await service.ApproveAsync(cs.Id, Harness.Priya);
        var (lost, claimsTaken) = (0, 0);
        store.OnClaim = () => { claimsTaken++; return Task.CompletedTask; };
        store.OnUpdate = next => next.Status == ChangeSetStatus.Applied && lost++ == 0 ? throw new Busy() : Task.CompletedTask;

        Assert.Equal(ChangeSetStatus.Applied, (await service.ApplyAsync(cs.Id, Harness.Priya)).Status);
        Assert.Equal((2, 1), (domain.ApplyRuns, claimsTaken)); // two tries, one claim
    }

    /// <summary>Round 2, nits: while it waits, a store that cannot say whether the apply is held is read as "held".</summary>
    [Fact]
    public async Task A_store_that_cannot_say_whether_it_is_held_is_read_as_held()
    {
        var memory = new InMemoryChangeSetStore();
        var store = new Wrapped(memory);
        var (service, domain, clock) = Over(store, autoApply: false);
        var cs = await service.ProposeAsync(domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        cs = await service.ApproveAsync(cs.Id, Harness.Priya);
        Assert.True(await memory.TryClaimApplyAsync(cs.Id, cs.Version, clock.UtcNow, clock.UtcNow + Lease, default));
        store.OnHeld = () => throw new TimeoutException("busy");

        service.ApplyWait = TimeSpan.FromMilliseconds(80);
        var answer = await service.ApplyAsync(cs.Id, Harness.Priya);
        Assert.Equal((ChangeSetStatus.Approved, "being-applied"), (answer.Status, StatusReasons.Of(answer)!.Value.Code));
        Assert.Equal(0, domain.ApplyRuns);
    }

    /// <summary>
    /// Round 2, 3: a lease of zero, or a negative one, would mean no claim ever holds - the protection off, with nothing to show
    /// it. There is no service with such options, as with self-approval outside Development.
    /// </summary>
    [Theory]
    [InlineData(0), InlineData(-5), InlineData(0.5)]
    public void A_lease_too_short_to_hold_anything_stops_the_app(double seconds)
    {
        var options = new VetoableOptions { ApplyLease = TimeSpan.FromSeconds(seconds) };
        Assert.Contains("ApplyLease", options.ApplyLeaseRefusal);
        var domain = new TestDomain();
        var ex = Assert.Throws<InvalidOperationException>(() => new ChangeSetService(new InMemoryChangeSetStore(), domain, domain, new DefaultApprovalPolicy(), new TestAuthorizer(), domain, new TestClock(), options));
        Assert.Contains("at least 1 second", ex.Message);
        Assert.Null(new VetoableOptions { ApplyLease = TimeSpan.FromSeconds(1) }.ApplyLeaseRefusal);
        Assert.Null(new VetoableOptions().ApplyLeaseRefusal);
    }

    private static (ChangeSetService Service, TestDomain Domain, TestClock Clock) Over(IChangeSetStore store, bool autoApply)
    {
        var (domain, clock) = (new TestDomain(), new TestClock());
        return (new ChangeSetService(store, domain, domain, new DefaultApprovalPolicy(), new TestAuthorizer(), domain, clock,
            new VetoableOptions { AutoApplyOnFinalApproval = autoApply }, new AgentProfiles().Add(Harness.Agent.Id, [TestDomain.RefundAction, TestDomain.SmallRefundAction])), domain, clock);
    }

    /// <summary>
    /// Review of #151, 2: the approval wrote the claim, and the very next step failed before any attempt was started with it (the
    /// store was away; the caller cancelled). The claim is given back: the suggestion does not wait out the claim's time.
    /// </summary>
    [Fact]
    public async Task A_failure_right_after_the_approval_gives_the_approvals_claim_back()
    {
        var memory = new InMemoryChangeSetStore();
        var store = new Wrapped(memory);
        var (service, domain, clock) = Over(store, autoApply: true);
        var cs = await service.ProposeAsync(domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);

        // The first read after the approval's write (with its claim) fails: a connection that dropped at that moment.
        var dropped = 0;
        store.OnGet = async () => { await Task.Yield(); if (store.ApprovalClaimed && dropped++ == 0) throw new TimeoutException("the connection dropped"); };
        await Assert.ThrowsAsync<TimeoutException>(() => service.ApproveAsync(cs.Id, Harness.Priya));
        store.OnGet = null;
        Assert.True(store.ApprovalClaimed);

        var now = (await memory.GetAsync(cs.Id, default))!;
        Assert.Equal((ChangeSetStatus.Approved, true), (now.Status, now.ApplyRequested));
        Assert.Null(await memory.GetApplyHeldUntilAsync(cs.Id, clock.UtcNow, default)); // given back: not held for two minutes
        Assert.Single(await memory.ListDueAsync(clock.UtcNow, 10, default)); // so the sweeper finishes it on its next round
        Assert.Equal(ChangeSetStatus.Applied, (await service.ApplyAsync(cs.Id)).Status);
        Assert.Equal(1, domain.ApplyRuns);
    }

    /// <summary>
    /// Review of #151, 6: the store cannot answer the claim now (SQLite's one writer is busy with the runner that has it). That
    /// is "not now", not an error of the apply: nothing is run, the caller waits like any late runner.
    /// </summary>
    [Fact]
    public async Task A_claim_the_store_cannot_answer_now_is_read_as_held()
    {
        var store = new Wrapped(new InMemoryChangeSetStore());
        var (service, domain, _) = Over(store, autoApply: false);
        var cs = await service.ProposeAsync(domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        cs = await service.ApproveAsync(cs.Id, Harness.Priya);

        var busy = 2;
        store.OnClaim = () => busy-- > 0 ? throw new TimeoutException("database is locked") : Task.CompletedTask;
        Assert.Equal(ChangeSetStatus.Approved, (await service.ApplyUnlessHeldAsync(cs.Id)).Status); // the sweeper: moves on
        Assert.Equal(0, domain.ApplyRuns);
        Assert.Equal(ChangeSetStatus.Applied, (await service.ApplyAsync(cs.Id, Harness.Priya)).Status); // a caller: looks again, and applies when it can
        Assert.Equal(1, domain.ApplyRuns);
        Assert.Equal(0, (await store.GetAsync(cs.Id, default))!.Attempts); // never counted as a failed attempt
    }

    /// <summary>
    /// Review of #151, 1: an attempt is written only by the runner that holds the apply. Written beside a runner that is inside the
    /// method, it would end that runner's claim and make the method run again.
    /// </summary>
    [Fact]
    public async Task A_failed_attempt_is_not_written_beside_a_runner_that_is_inside_the_method()
    {
        var (h, cs) = await Approved();
        var (inside, gate) = HoldFirstRun(h);
        var first = Task.Run(() => h.Service.ApplyAsync(cs.Id, Harness.Priya));
        await inside;

        var after = await h.Service.RecordFailedAttemptAsync(cs.Id, new InvalidOperationException("the user directory is down"));
        Assert.Equal((cs.Version, 0), (after.Version, after.Attempts));
        Assert.NotNull(await h.Store.GetApplyHeldUntilAsync(cs.Id, h.Clock.UtcNow, default)); // the runner's claim is still there

        gate.SetResult();
        Assert.Equal(ChangeSetStatus.Applied, (await first).Status);
        Assert.Equal(1, h.Domain.ApplyRuns);
        await InvariantChecker.AssertAllAsync(h);
    }

    /// <summary>Review of #151, 3: a store with no claims at all. The apply works as before the claims: applied once, nobody waits.</summary>
    [Fact]
    public async Task With_a_store_that_keeps_no_claims_the_apply_works_as_before()
    {
        var (service, domain, _) = Over(new EditedChanges(new InMemoryChangeSetStore()), autoApply: false);
        var cs = await service.ProposeAsync(domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await service.ApproveAsync(cs.Id, Harness.Priya);
        domain.InsideApply = (_, _) => Task.Delay(30);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => service.ApplyAsync(cs.Id))));
        Assert.All(results, r => Assert.Equal(ChangeSetStatus.Applied, r.Status)); // the losers of the last write get the result (B30)
        Assert.Equal(1, domain.AppliedMutations);
        Assert.InRange(domain.ApplyRuns, 2, 4); // and the method ran in more than one of them: what IApplyClaims is for
    }

    /// <summary>A stored claim is believed for at most an hour, and the lease is at most half of that (review of #151, nits).</summary>
    [Fact]
    public async Task A_claim_further_away_than_an_hour_does_not_hold_and_the_lease_is_at_most_thirty_minutes()
    {
        var (h, cs) = await Approved();
        var now = h.Clock.UtcNow;
        Assert.True(await h.Store.TryClaimApplyAsync(cs.Id, cs.Version, now, now.AddDays(3650), default)); // a clock that jumped, a row edited by hand
        Assert.Null(await h.Store.GetApplyHeldUntilAsync(cs.Id, now, default));
        Assert.True(await h.Store.TryClaimApplyAsync(cs.Id, cs.Version, now, now.AddHours(1), default)); // exactly an hour is the most
        Assert.Equal(now.AddHours(1), await h.Store.GetApplyHeldUntilAsync(cs.Id, now, default));

        Assert.Equal(TimeSpan.FromMinutes(30), new VetoableOptions { ApplyLease = TimeSpan.FromHours(5) }.EffectiveApplyLease);
        Assert.Equal(TimeSpan.FromSeconds(20), new VetoableOptions { ApplyLease = TimeSpan.FromSeconds(20) }.EffectiveApplyLease);
    }

    private static async Task<ChangeSet> ExpireAsync(Harness h, ChangeSet cs)
    {
        h.Clock.UtcNow = cs.ExpiresAtUtc;
        return await h.Service.ExpireAsync(cs.Id);
    }
}
