namespace Vetoable.Core.Tests;

public class ChangeSetServiceTests
{
    [Fact]
    public async Task Propose_creates_pending_with_diff_and_audit_and_does_not_touch_data()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m), Harness.Agent, InitiatorKind.Agent);

        Assert.Equal(ChangeSetStatus.Pending, cs.Status);
        Assert.Equal(2, cs.RequiredApprovals); // Money
        Assert.Contains(cs.Diff.Changes[0].Fields, f => f is { Field: "Refunded", Before: "0.00", After: "20.00" });
        Assert.Equal("Delivered", h.Domain.Get(1).Status); // R6
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Agent_cannot_approve_and_author_cannot_approve_own()
    {
        var h = new Harness();
        var byAgent = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m), Harness.Agent, InitiatorKind.Agent);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.ApproveAsync(byAgent.Id, Harness.Agent));

        var byJordan = await h.Service.ProposeAsync(h.Domain.Refund(2, 20m), Harness.Jordan, InitiatorKind.Human);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.ApproveAsync(byJordan.Id, Harness.Jordan));
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Same_person_cannot_approve_twice()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        await Assert.ThrowsAnyAsync<VetoableException>(() => h.Service.ApproveAsync(cs.Id, Harness.Jordan));
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Two_approvals_then_auto_apply_changes_data_once()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m), Harness.Agent, InitiatorKind.Agent);

        var afterFirst = await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        Assert.Equal(ChangeSetStatus.Pending, afterFirst.Status);
        Assert.Equal(0m, h.Domain.Get(1).Refunded);

        var afterSecond = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        Assert.Equal(ChangeSetStatus.Applied, afterSecond.Status);
        Assert.Equal(20m, h.Domain.Get(1).Refunded);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Data_changed_after_approval_makes_it_stale_and_nothing_is_applied()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);

        h.Domain.TouchDirectly(1, refunded: 5m); // someone changed the order meanwhile

        var result = await h.Service.ApplyAsync(cs.Id);
        Assert.Equal(ChangeSetStatus.Stale, result.Status); // R3
        Assert.Equal(5m, h.Domain.Get(1).Refunded);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Changed_action_signature_after_deploy_makes_it_stale()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);

        h.Domain.RefundSignature = "sig-v2"; // R9

        var result = await h.Service.ApplyAsync(cs.Id);
        Assert.Equal(ChangeSetStatus.Stale, result.Status);
        Assert.Equal(0m, h.Domain.Get(1).Refunded);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Revoked_author_permission_is_rechecked_at_apply()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);

        h.Auth.Revoked.Add(Harness.Agent.Id); // R8

        var result = await h.Service.ApplyAsync(cs.Id);
        Assert.Equal(ChangeSetStatus.Failed, result.Status);
        Assert.Equal(0m, h.Domain.Get(1).Refunded);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Reject_withdraw_and_expire_are_terminal()
    {
        var h = new Harness();
        var a = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m), Harness.Agent, InitiatorKind.Agent);
        var rejected = await h.Service.RejectAsync(a.Id, Harness.Jordan, "duplicate request");
        Assert.Equal(ChangeSetStatus.Rejected, rejected.Status);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => h.Service.ApproveAsync(a.Id, Harness.Priya));

        var b = await h.Service.ProposeAsync(h.Domain.Refund(2, 20m), Harness.Jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Withdrawn, (await h.Service.WithdrawAsync(b.Id, Harness.Jordan)).Status);

        var c = await h.Service.ProposeAsync(h.Domain.Refund(3, 20m), Harness.Agent, InitiatorKind.Agent);
        await Assert.ThrowsAnyAsync<VetoableException>(() => h.Service.ExpireAsync(c.Id));
        h.Clock.UtcNow += TimeSpan.FromDays(8);
        Assert.Equal(ChangeSetStatus.Expired, (await h.Service.ExpireAsync(c.Id)).Status);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Refund_larger_than_paid_is_refused_at_propose()
    {
        var h = new Harness();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.Service.ProposeAsync(h.Domain.Refund(1, 500m), Harness.Agent, InitiatorKind.Agent));
        Assert.Empty(h.Store.All());
    }

    [Fact]
    public async Task Tampering_with_audit_is_detected()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        var audit = (await h.Store.GetAuditAsync(default)).ToList();
        Assert.Null(AuditChain.FindBreak(audit));

        audit[0] = audit[0] with { ActorId = "someone-else" };
        Assert.Equal(1, AuditChain.FindBreak(audit));
    }
}
