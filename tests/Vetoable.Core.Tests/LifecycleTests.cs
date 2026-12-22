namespace Vetoable.Core.Tests;

/// <summary>ADR 0005 in the core: events per transition, the apply actor, the race loser, transient attempts.</summary>
public class LifecycleTests
{
    [Fact]
    public async Task Every_transition_is_one_event_without_field_values()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 42.5m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);

        var types = h.Store.Events.Where(e => e.Subject == cs.Id).Select(e => e.Type).ToList();
        Assert.Equal(["vetoable.changeset.proposed", "vetoable.changeset.approval_added", "vetoable.changeset.approved", "vetoable.changeset.applied"], types);
        Assert.All(h.Store.Events, e => Assert.DoesNotContain("42.5", e.DataJson)); // never field values
        Assert.Contains("\"specversion\":\"1.0\"", h.Store.Events[0].ToCloudEvent());
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task The_store_reads_back_one_changesets_events_after_a_version_ADR_0008()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 42.5m), Harness.Agent, InitiatorKind.Agent);
        var other = await h.Service.ProposeAsync(h.Domain.Refund(2, 1m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);

        var all = await h.Store.GetEventsAsync(cs.Id, 0, default);
        Assert.Equal([1L, 2, 3, 4], all.Select(e => e.Version));
        Assert.All(all, e => Assert.Equal(cs.Id, e.Subject));
        Assert.Equal(all.Skip(2).Select(e => e.Id), (await h.Store.GetEventsAsync(cs.Id, 2, default)).Select(e => e.Id));
        Assert.Single(await h.Store.GetEventsAsync(other.Id, 0, default));
        Assert.Equal(all[0], ChangeSetEvent.FromCloudEvent(all[0].ToCloudEvent()) with { DataJson = all[0].DataJson });
    }

    [Fact]
    public async Task Applying_an_applied_change_again_returns_the_result_B30()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        var first = await h.Service.ApplyAsync(cs.Id, Harness.Priya);
        var second = await h.Service.ApplyAsync(cs.Id, Harness.Priya); // a second click, or a race loser that came late
        Assert.Equal(ChangeSetStatus.Applied, second.Status);
        Assert.Equal(first.Version, second.Version);
        Assert.Single((await h.Store.GetAuditAsync(default)).Where(a => a.ChangeSetId == cs.Id && a.Event == "Applied"));
    }

    /// <summary>Each revert touches another order, so only the "original is no longer applied" check can stop the second.</summary>
    private sealed class PlanRefund(TestDomain domain) : IRevertPlanner
    {
        private int _next = 2;
        public ActionCall Plan(ChangeSet original) => domain.Refund(_next++, 1m);
    }

    [Fact]
    public async Task Of_two_reverts_of_one_change_the_second_fails_without_writing_ADR_0009()
    {
        var hr = new Harness(revertPlanner: new PlanRefund(new TestDomain()));
        var original = await hr.Service.ProposeAsync(hr.Domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        await hr.Service.ApproveAsync(original.Id, Harness.Jordan);
        Assert.Equal(ChangeSetStatus.Applied, (await hr.Service.ApproveAsync(original.Id, Harness.Priya)).Status);

        var a = await hr.Service.ProposeRevertAsync(original.Id, Harness.Priya);
        var b = await hr.Service.ProposeRevertAsync(original.Id, Harness.Marcus);
        Assert.Equal(2, a.RequiredApprovals); // at least the original's
        await hr.Service.ApproveAsync(a.Id, Harness.Jordan);
        Assert.Equal(ChangeSetStatus.Applied, (await hr.Service.ApproveAsync(a.Id, Harness.Marcus)).Status);
        await hr.Service.ApproveAsync(b.Id, Harness.Jordan);
        var late = await hr.Service.ApproveAsync(b.Id, Harness.Priya);
        Assert.Equal(ChangeSetStatus.Failed, late.Status);
        Assert.Contains("no longer applied", late.StatusReason);
        Assert.Equal(ChangeSetStatus.Reverted, (await hr.Store.GetAsync(original.Id, default))!.Status);
        Assert.Single((await hr.Store.GetAuditAsync(default)).Where(e => e.ChangeSetId == original.Id && e.Event == "Reverted"));
        await InvariantChecker.AssertAllAsync(hr);
    }

    [Fact]
    public async Task Auto_apply_is_done_by_the_last_approver_B28()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        Assert.Equal("priya", (await h.Store.GetAuditAsync(default)).Single(a => a.ChangeSetId == cs.Id && a.Event == "Applied").ActorId);
    }

    [Fact]
    public async Task A_person_who_may_approve_may_apply_and_is_named_B28()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);

        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.ApplyAsync(cs.Id, Harness.Agent));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.ApplyAsync(cs.Id, Harness.Jordan.Via(Harness.Agent)));
        h.Auth.Revoked.Add("marcus");
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.ApplyAsync(cs.Id, Harness.Marcus));

        Assert.Equal(ChangeSetStatus.Applied, (await h.Service.ApplyAsync(cs.Id, Harness.Jordan)).Status);
        Assert.Equal("jordan", (await h.Store.GetAuditAsync(default)).Single(a => a.ChangeSetId == cs.Id && a.Event == "Applied").ActorId);
    }

    [Fact]
    public async Task The_loser_of_an_apply_race_gets_the_result_not_an_error_B30()
    {
        var h = new Harness(autoApply: false, writeDelay: TimeSpan.FromMilliseconds(5));
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => h.Service.ApplyAsync(cs.Id))));
        Assert.All(results, r => Assert.Equal(ChangeSetStatus.Applied, r.Status));
        Assert.Equal(1, h.Domain.AppliedMutations);
        Assert.Equal(1, h.Domain.ApplyRuns); // and the losers ran nothing: they waited for the one that had the claim (ADR 0032)
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Transient_failure_keeps_it_approved_and_counts_the_attempt_B27()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        h.Domain.TransientFailuresLeft = 1;

        await Assert.ThrowsAsync<VetoableTransientException>(() => h.Service.ApplyAsync(cs.Id));
        var after = (await h.Store.GetAsync(cs.Id, default))!;
        Assert.Equal((ChangeSetStatus.Approved, 1, true), (after.Status, after.Attempts, after.ApplyRequested));
        Assert.True(after.NextAttemptAtUtc > h.Clock.UtcNow);
        Assert.Contains(h.Store.Events, e => e.Type == "vetoable.changeset.apply_retry_scheduled");

        Assert.Equal(ChangeSetStatus.Applied, (await h.Service.ApplyAsync(cs.Id)).Status);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task After_too_many_transient_failures_it_is_given_up()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        h.Domain.TransientFailuresLeft = 100;

        for (var i = 0; i < 4; i++) await Assert.ThrowsAsync<VetoableTransientException>(() => h.Service.ApplyAsync(cs.Id));
        var last = await h.Service.ApplyAsync(cs.Id);
        Assert.Equal(ChangeSetStatus.Failed, last.Status);
        Assert.StartsWith("Gave up after 5 attempts", last.StatusReason);
        Assert.Equal(0, h.Domain.AppliedMutations);
        await InvariantChecker.AssertAllAsync(h);
    }
}
