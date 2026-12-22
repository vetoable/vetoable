namespace Vetoable.Core.Tests;

/// <summary>R1 and R9 at propose: what the code declares decides approvals, never the caller. TTL is enforced.</summary>
public class PolicyTests
{
    [Fact]
    public async Task Caller_cannot_downgrade_the_category()
    {
        var h = new Harness();
        var forged = h.Domain.Refund(1, 10m) with { Category = ActionCategory.Ordinary }; // refunds.issue is Money in code
        var cs = await h.Service.ProposeAsync(forged, Harness.Agent, InitiatorKind.Agent);
        Assert.Equal(ActionCategory.Money, cs.Action.Category);
        Assert.Equal(2, cs.RequiredApprovals);
    }

    [Fact]
    public async Task Approvals_declared_in_code_are_enforced()
    {
        var h = new Harness();
        h.Domain.SmallRefundRequiredApprovals = 3;
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        Assert.Equal(3, cs.RequiredApprovals);

        Assert.Equal(ChangeSetStatus.Pending, (await h.Service.ApproveAsync(cs.Id, Harness.Jordan)).Status);
        Assert.Equal(ChangeSetStatus.Pending, (await h.Service.ApproveAsync(cs.Id, Harness.Priya)).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await h.Service.ApproveAsync(cs.Id, Harness.Marcus)).Status);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Policy_stricter_than_the_code_wins()
    {
        var h = new Harness();
        h.Domain.SmallRefundRequiredApprovals = 1;
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent); // Money → policy says 2
        Assert.Equal(2, cs.RequiredApprovals);
    }

    [Fact]
    public async Task Call_built_for_another_version_of_the_code_is_refused_at_propose()
    {
        var h = new Harness();
        var old = h.Domain.Refund(1, 10m) with { SignatureHash = "sig-v0" };
        await Assert.ThrowsAnyAsync<VetoableException>(() => h.Service.ProposeAsync(old, Harness.Agent, InitiatorKind.Agent));
        Assert.Empty(h.Store.All());
    }

    [Fact]
    public async Task Unknown_action_is_refused()
    {
        var h = new Harness();
        await Assert.ThrowsAnyAsync<VetoableException>(() =>
            h.Service.ProposeAsync(new ActionCall("x.y", "s", "{}"), Harness.Jordan, InitiatorKind.Human));
    }

    [Fact]
    public async Task Expired_change_cannot_be_approved()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        h.Clock.UtcNow += TimeSpan.FromDays(8);

        await Assert.ThrowsAsync<InvalidTransitionException>(() => h.Service.ApproveAsync(cs.Id, Harness.Jordan));
        Assert.Equal(ChangeSetStatus.Expired, (await h.Store.GetAsync(cs.Id, default))!.Status);
        Assert.Equal(0, h.Domain.AppliedMutations);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Approved_change_that_waited_too_long_expires_instead_of_applying()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        h.Clock.UtcNow += TimeSpan.FromDays(30);

        Assert.Equal(ChangeSetStatus.Expired, (await h.Service.ApplyAsync(cs.Id)).Status);
        Assert.Equal(0, h.Domain.AppliedMutations);
    }

    [Fact]
    public async Task Approver_who_lost_the_right_before_apply_makes_it_fail_R8()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        h.Auth.Revoked.Add("priya"); // Priya left the company before apply

        var result = await h.Service.ApplyAsync(cs.Id);
        Assert.Equal(ChangeSetStatus.Failed, result.Status);
        Assert.Contains("priya", result.StatusReason);
        Assert.Equal(0, h.Domain.AppliedMutations);
    }
}

public class DecisionOrderTests
{
    [Fact]
    public async Task Someone_without_rights_cannot_even_expire_a_change_N11()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        h.Clock.UtcNow += TimeSpan.FromDays(8);
        h.Auth.Revoked.Add("marcus");

        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.ApproveAsync(cs.Id, Harness.Marcus));
        Assert.Equal(1, (await h.Store.GetAsync(cs.Id, default))!.Version); // nothing written
    }

    [Fact]
    public async Task Rejecting_an_expired_change_marks_it_expired()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        h.Clock.UtcNow += TimeSpan.FromDays(8);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => h.Service.RejectAsync(cs.Id, Harness.Jordan, "late"));
        Assert.Equal(ChangeSetStatus.Expired, (await h.Store.GetAsync(cs.Id, default))!.Status);
    }

    [Fact]
    public async Task Reject_needs_the_right_to_decide()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        h.Auth.Revoked.Add("marcus");
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.RejectAsync(cs.Id, Harness.Marcus, "no"));
        Assert.Equal(ChangeSetStatus.Pending, (await h.Store.GetAsync(cs.Id, default))!.Status);
    }

    [Fact]
    public async Task Expiry_boundary_is_inclusive()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        h.Clock.UtcNow = cs.ExpiresAtUtc;
        await Assert.ThrowsAsync<InvalidTransitionException>(() => h.Service.ApproveAsync(cs.Id, Harness.Jordan));
    }
}
