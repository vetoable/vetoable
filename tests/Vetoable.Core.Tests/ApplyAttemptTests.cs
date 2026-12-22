using System.Data.Common;
using System.Reflection;

namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0005 §4, ADR 0018 §5, ADR 0023, B27: what one apply attempt does when the app or the database fails. A transient failure
/// keeps the change approved with one more attempt and a later retry; a lost race on the change's own row is tried again at
/// once; the caller's cancellation changes nothing; anything else ends the change as failed with a reason fit for people.
/// </summary>
public class ApplyAttemptTests
{
    private sealed class Busy() : DbException("database is locked") { public int SqliteErrorCode => 5; }

    /// <summary>The test domain's apply, with a failure the test chooses before the action runs.</summary>
    private sealed class FailingApplier(TestDomain domain) : IApplier
    {
        public Func<Exception?> Before { get; set; } = () => null;
        public int Calls { get; private set; }

        public Task<ApplyOutcome> ApplyAsync(ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay,
            IReadOnlyList<Principal> approvers, Func<Diff, CancellationToken, Task<bool>> record, CancellationToken ct)
        {
            Calls++;
            return Before() is { } failure ? throw failure : domain.ApplyAsync(action, actingAs, expectedFingerprint, replay, approvers, record, ct);
        }
    }

    /// <summary>The memory store, except that an update the test picks fails (an error) or loses (false).</summary>
    public class FlakyStore : DispatchProxy
    {
        public IChangeSetStore Inner { get; set; } = null!;
        public Func<ChangeSet, Exception?> Fail { get; set; } = _ => null;
        public Func<ChangeSet, bool> Lose { get; set; } = _ => false;
        public int Updates { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IChangeSetStore.TryUpdateAsync))
            {
                Updates++;
                var next = (ChangeSet)args![0]!;
                if (Fail(next) is { } failure) return Task.FromException<bool>(failure);
                if (Lose(next)) return Task.FromResult(false);
            }
            try { return method.Invoke(Inner, args); }
            catch (TargetInvocationException e) { throw e.InnerException!; }
        }
    }

    private sealed class Rig
    {
        public TestDomain Domain { get; } = new();
        public TestClock Clock { get; } = new();
        public InMemoryChangeSetStore Memory { get; } = new();
        public FailingApplier Applier { get; }
        public FlakyStore Flaky { get; }
        public ChangeSetService Service { get; }

        public Rig(int maxAttempts = 5)
        {
            Applier = new FailingApplier(Domain);
            var store = DispatchProxy.Create<IChangeSetStore, FlakyStore>();
            Flaky = (FlakyStore)(object)store;
            Flaky.Inner = Memory;
            Service = new ChangeSetService(store, Domain, Applier, new DefaultApprovalPolicy(), new TestAuthorizer(), Domain, Clock,
                new VetoableOptions { AutoApplyOnFinalApproval = false, MaxApplyAttempts = maxAttempts },
                new AgentProfiles().Add(Harness.Agent.Id, [TestDomain.SmallRefundAction]));
        }

        public async Task<ChangeSet> Pending() =>
            await Service.ProposeAsync(Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);

        public async Task<ChangeSet> Approved() => await Service.ApproveAsync((await Pending()).Id, Harness.Jordan);

        public ChangeSet Get(Guid id) => Memory.GetAsync(id, default).Result!;
    }

    [Fact]
    public async Task A_transient_failure_counts_an_attempt_and_each_retry_waits_twice_as_long_up_to_five_minutes()
    {
        var rig = new Rig(maxAttempts: 20);
        var cs = await rig.Approved();
        rig.Applier.Before = () => new TimeoutException();
        var waits = new List<double>();
        for (var i = 1; i <= 10; i++)
        {
            var ex = await Assert.ThrowsAsync<VetoableTransientException>(() => rig.Service.ApplyAsync(cs.Id));
            Assert.IsType<TimeoutException>(ex.Failure);
            var stored = rig.Get(cs.Id);
            Assert.Equal((ChangeSetStatus.Approved, i, true, cs.Version + i), (stored.Status, stored.Attempts, stored.ApplyRequested, stored.Version));
            Assert.Equal("Could not be applied now (TimeoutException).", stored.StatusReason);
            waits.Add((stored.NextAttemptAtUtc!.Value - rig.Clock.UtcNow).TotalSeconds);
        }
        Assert.Equal([2, 4, 8, 16, 32, 64, 128, 256, 300, 300], waits);
        Assert.Equal(0, rig.Domain.AppliedMutations);
    }

    [Fact]
    public async Task The_last_allowed_attempt_gives_up_and_says_how_many_were_made()
    {
        var rig = new Rig(maxAttempts: 3);
        var cs = await rig.Approved();
        rig.Applier.Before = () => new TimeoutException();
        await Assert.ThrowsAsync<VetoableTransientException>(() => rig.Service.ApplyAsync(cs.Id));
        await Assert.ThrowsAsync<VetoableTransientException>(() => rig.Service.ApplyAsync(cs.Id, Harness.Priya));
        var last = await rig.Service.ApplyAsync(cs.Id);
        Assert.Equal((ChangeSetStatus.Failed, 3), (last.Status, last.Attempts));
        Assert.Equal("Gave up after 3 attempts. Could not be applied now (TimeoutException).", last.StatusReason);
        Assert.Equal(("gave-up", last.StatusReason), StatusReasons.Of(last));
    }

    [Fact]
    public async Task A_failure_the_sweeper_meets_is_an_attempt_with_a_reason_for_people_only()
    {
        var rig = new Rig(maxAttempts: 2);
        var cs = await rig.Approved();
        var once = await rig.Service.RecordFailedAttemptAsync(cs.Id, new InvalidOperationException("directory down"));
        Assert.Equal((ChangeSetStatus.Approved, 1, true), (once.Status, once.Attempts, once.ReasonForPeopleOnly));
        Assert.Equal("Unexpected error (InvalidOperationException); see the application log.", once.StatusReason);
        var twice = await rig.Service.RecordFailedAttemptAsync(cs.Id, new InvalidOperationException());
        Assert.Equal((ChangeSetStatus.Failed, 2), (twice.Status, twice.Attempts));

        var pending = await rig.Pending();
        Assert.Equal(pending, await rig.Service.RecordFailedAttemptAsync(pending.Id, new Exception()));
    }

    [Fact]
    public async Task The_callers_cancellation_leaves_the_change_approved_and_uncounted()
    {
        var rig = new Rig();
        var cs = await rig.Approved();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Service.ApplyAsync(cs.Id, cancelled.Token));
        Assert.Equal(cs, rig.Get(cs.Id));

        rig.Applier.Before = () => new TaskCanceledException("the app's own HTTP timeout"); // nobody cancelled us: transient
        await Assert.ThrowsAsync<VetoableTransientException>(() => rig.Service.ApplyAsync(cs.Id));
        Assert.Equal((ChangeSetStatus.Approved, 1), (rig.Get(cs.Id).Status, rig.Get(cs.Id).Attempts));
    }

    public static TheoryData<Exception, string, bool> Refusals => new()
    {
        { new InvalidOperationException("Sequence contains no elements, table dbo.Orders"), "Unexpected error (InvalidOperationException); see the application log.", false },
        { new BusinessRuleException("Order 1 is closed."), "Order 1 is closed.", false },
        { new VetoableException("Order 1 was not found."), "Order 1 was not found.", false },
        { new VetoablePeopleOnlyException("refunds.small changed 2 rows of OrderAudit"), "refunds.small changed 2 rows of OrderAudit", true },
    };

    [Theory, MemberData(nameof(Refusals))]
    public async Task Any_other_failure_ends_the_change_with_only_words_written_for_people(Exception failure, string reason, bool peopleOnly)
    {
        var rig = new Rig();
        var cs = await rig.Approved();
        rig.Applier.Before = () => failure;
        var failed = await rig.Service.ApplyAsync(cs.Id);
        Assert.Equal((ChangeSetStatus.Failed, reason, peopleOnly, 0), (failed.Status, failed.StatusReason, failed.ReasonForPeopleOnly, failed.Attempts));
        Assert.Equal(failed, rig.Get(cs.Id));
    }

    [Theory]
    [InlineData(3, ChangeSetStatus.Applied, 0)]  // lost three times on its own row, won on the fourth try: no attempt counted
    [InlineData(4, ChangeSetStatus.Approved, 1)] // the fourth loss is an attempt like any other
    public async Task A_race_lost_on_the_changes_own_row_is_tried_again_at_once(int losses, ChangeSetStatus status, int attempts)
    {
        var rig = new Rig();
        var cs = await rig.Approved();
        var lost = 0;
        rig.Flaky.Fail = next => next.Status == ChangeSetStatus.Applied && lost++ < losses ? new Busy() : null;
        if (status == ChangeSetStatus.Applied) Assert.Equal(ChangeSetStatus.Applied, (await rig.Service.ApplyAsync(cs.Id)).Status);
        else await Assert.ThrowsAsync<VetoableTransientException>(() => rig.Service.ApplyAsync(cs.Id));
        Assert.Equal((status, attempts, 4), (rig.Get(cs.Id).Status, rig.Get(cs.Id).Attempts, rig.Applier.Calls));
    }

    [Fact]
    public async Task A_race_lost_on_the_apps_data_is_an_attempt_and_not_tried_again_at_once()
    {
        var rig = new Rig();
        var cs = await rig.Approved();
        var first = true;
        rig.Applier.Before = () => { var b = first; first = false; return b ? new Busy() : null; };
        await Assert.ThrowsAsync<VetoableTransientException>(() => rig.Service.ApplyAsync(cs.Id));
        Assert.Equal((1, 1), (rig.Applier.Calls, rig.Get(cs.Id).Attempts));
        Assert.Equal(ChangeSetStatus.Applied, (await rig.Service.ApplyAsync(cs.Id)).Status);
    }

    [Fact]
    public async Task A_late_reach_outside_fails_a_waiting_change_and_leaves_a_decided_one()
    {
        var rig = new Rig();
        var waiting = await rig.Pending();
        await rig.Service.FailLateAsync(waiting.Id, "It wrote to the network after its run.");
        Assert.Equal((ChangeSetStatus.Failed, "It wrote to the network after its run."), (rig.Get(waiting.Id).Status, rig.Get(waiting.Id).StatusReason));

        var approved = await rig.Approved();
        await rig.Service.FailLateAsync(approved.Id, "late");
        Assert.Equal(ChangeSetStatus.Failed, rig.Get(approved.Id).Status);

        var applied = await rig.Service.ApplyAsync((await rig.Approved()).Id);
        await rig.Service.FailLateAsync(applied.Id, "late");
        Assert.Equal(applied, rig.Get(applied.Id));
    }

    [Theory]
    [InlineData(4, ChangeSetStatus.Failed)]   // read again after each lost write, and the fifth write lands
    [InlineData(5, ChangeSetStatus.Pending)]  // five lost writes: it stops trying
    public async Task A_late_failure_reads_again_after_a_lost_write_at_most_five_times(int lost, ChangeSetStatus status)
    {
        var rig = new Rig();
        var cs = await rig.Pending();
        var n = 0;
        rig.Flaky.Lose = _ => n++ < lost;
        await rig.Service.FailLateAsync(cs.Id, "late");
        Assert.Equal(status, rig.Get(cs.Id).Status);
        Assert.Equal(Math.Min(lost + 1, 5), rig.Flaky.Updates);
    }
}
