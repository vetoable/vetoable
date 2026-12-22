namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0009 §1, retro S3-1, recheck R1, R2, R8, E11, ADR 0006: who may take a change back and decide on the take-back. The right
/// is a right over the original - for the built-in revert alone; a compensation action also needs the ordinary right - and it is
/// checked again when the take-back is applied.
/// </summary>
public class TakeBackRightsTests
{
    private const string Revert = RevertAction.Name;

    private sealed class Rights : IVetoableAuthorizer, IRowScopeCheck
    {
        public HashSet<string> NoApprove { get; } = new(); // "person:action"
        public HashSet<string> Hidden { get; } = new();    // "person:entity"
        public bool SeesRows { get; set; } = true;
        public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(!Hidden.Contains($"{p.Id}:{entity}"));
        public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(!NoApprove.Contains($"{p.Id}:{cs.Action.ActionName}"));
        public Task<bool> CanSeeChangedRowsAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) => Task.FromResult(SeesRows);
        public Task<bool> CanSeeRowAsync(Principal person, RecordRef record, CancellationToken ct) => Task.FromResult(SeesRows);
    }

    /// <summary>The test domain, which also knows the built-in revert: its run is a refund of the arguments it gets.</summary>
    private sealed class Catalog(TestDomain d) : IActionCatalog
    {
        public ActionDefinition? Find(string name) => name == Revert ? new(Revert, d.RefundSignature, ActionCategory.Ordinary) : d.Find(name);
    }

    /// <summary>Plans the built-in revert, or a declared compensation (refunds.issue, a Money action).</summary>
    private sealed class Planner(TestDomain d) : IRevertPlanner
    {
        public bool Compensate { get; set; }
        public ActionCall Plan(ChangeSet original) =>
            Compensate ? d.Refund(3, 1m) : new ActionCall(Revert, d.RefundSignature, "{\"orderId\":2,\"amount\":1}");
        public string? CannotTakeBack(ChangeSet original) => original.Diff.Effects.Count > 5 ? "too-many" : null;
    }

    private sealed class Rig
    {
        public TestDomain Domain { get; } = new();
        public Rights Rights { get; } = new();
        public Planner Planner { get; }
        public InMemoryChangeSetStore Store { get; } = new();
        public ChangeSetService Service { get; }

        public Rig(bool autoApply = true, bool planner = true)
        {
            Planner = new Planner(Domain);
            Service = new ChangeSetService(Store, Domain, Domain, new DefaultApprovalPolicy(), Rights, new Catalog(Domain), new TestClock(),
                new VetoableOptions { AutoApplyOnFinalApproval = autoApply }, new AgentProfiles().Add(Harness.Agent.Id, [TestDomain.SmallRefundAction]),
                rowScopes: Rights, revertPlanner: planner ? Planner : null);
        }

        /// <summary>refunds.small by the agent, approved by Jordan: applied.</summary>
        public async Task<ChangeSet> Applied()
        {
            var cs = await Service.ProposeAsync(Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
            return await Service.ApproveAsync(cs.Id, Harness.Jordan);
        }

        public ChangeSet Get(Guid id) => Store.GetAsync(id, default).Result!;
    }

    [Fact]
    public async Task Only_a_person_acting_alone_who_may_approve_the_original_may_take_it_back()
    {
        var rig = new Rig();
        var original = await rig.Applied();
        var agent = await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ProposeRevertAsync(original.Id, Harness.Agent));
        Assert.Equal("Only people may take a change back.", agent.Message);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ProposeRevertAsync(original.Id, Harness.Priya.Via(Harness.Agent)));
        rig.Rights.NoApprove.Add("priya:refunds.small");
        var priya = await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ProposeRevertAsync(original.Id, Harness.Priya));
        Assert.Equal($"priya may not take back {original.Id}.", priya.Message);

        var revert = await rig.Service.ProposeRevertAsync(original.Id, Harness.Marcus);
        Assert.Equal((Revert, original.Id, ChangeSetStatus.Pending), (revert.Action.ActionName, revert.RevertOf, revert.Status));
    }

    [Fact]
    public async Task Only_an_applied_change_can_be_taken_back_and_only_through_the_take_back_path()
    {
        var rig = new Rig();
        var pending = await rig.Service.ProposeAsync(rig.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => rig.Service.ProposeRevertAsync(pending.Id, Harness.Priya));
        var direct = new ActionCall(Revert, rig.Domain.RefundSignature, "{\"orderId\":2,\"amount\":1}");
        Assert.Equal("Take a change back with ProposeRevertAsync.",
            (await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ProposeAsync(direct, Harness.Priya, InitiatorKind.Human))).Message);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ProposeAsync(rig.Domain.Refund(2, 1m), Harness.Priya, InitiatorKind.Human, revertOf: pending.Id));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.PreviewAsync(direct, Harness.Priya));
    }

    [Fact]
    public async Task Without_a_planner_taking_back_is_not_set_up_and_says_so()
    {
        var rig = new Rig(planner: false);
        var original = await rig.Applied();
        Assert.Equal(TakeBackCodes.NotSetUp, rig.Service.CannotTakeBack(original));
        var ex = await Assert.ThrowsAsync<VetoableException>(() => rig.Service.ProposeRevertAsync(original.Id, Harness.Priya));
        Assert.Equal("Taking changes back is not set up in this app.", ex.Message);
        Assert.Null(new Rig().Service.CannotTakeBack(original)); // with a planner, the planner's own rule
    }

    [Fact]
    public async Task A_take_back_needs_at_least_the_originals_approvals_and_never_the_proposers_own()
    {
        var rig = new Rig();
        var money = await rig.Service.ProposeAsync(rig.Domain.Refund(1, 10m), Principal.Human("sam"), InitiatorKind.Human);
        await rig.Service.ApproveAsync(money.Id, Harness.Jordan);
        Assert.Equal(ChangeSetStatus.Applied, (await rig.Service.ApproveAsync(money.Id, Harness.Marcus)).Status);
        var revert = await rig.Service.ProposeRevertAsync(money.Id, Harness.Priya);
        Assert.Equal(2, revert.RequiredApprovals); // the revert itself is Ordinary: one approval by policy
        Assert.Equal("The author may not decide on own ChangeSet.",
            (await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ApproveAsync(revert.Id, Harness.Priya))).Message);
    }

    [Fact]
    public async Task The_built_in_revert_is_decided_by_the_right_over_the_original_alone()
    {
        var rig = new Rig();
        var original = await rig.Applied();
        rig.Rights.NoApprove.Add($"marcus:{Revert}"); // not asked: the built-in revert is a right over the original
        var revert = await rig.Service.ProposeRevertAsync(original.Id, Harness.Priya);
        var done = await rig.Service.ApproveAsync(revert.Id, Harness.Marcus);
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        var reverted = rig.Get(original.Id);
        Assert.Equal((ChangeSetStatus.Reverted, $"Taken back by {revert.Id}."), (reverted.Status, reverted.StatusReason));
        Assert.Equal(("taken-back", $"Taken back by {revert.Id}."), StatusReasons.Of(reverted));
        Assert.Equal("Reverted", (await rig.Store.GetAuditAsync(original.Id, default)).Last().Event);
    }

    [Fact]
    public async Task A_compensation_also_needs_the_ordinary_right_to_approve_its_action()
    {
        var rig = new Rig();
        rig.Planner.Compensate = true;
        var original = await rig.Applied();
        var revert = await rig.Service.ProposeRevertAsync(original.Id, Harness.Priya);
        Assert.Equal((TestDomain.RefundAction, 2), (revert.Action.ActionName, revert.RequiredApprovals));
        rig.Rights.NoApprove.Add("marcus:refunds.issue");
        Assert.Equal($"marcus may not approve {revert.Id}.",
            (await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ApproveAsync(revert.Id, Harness.Marcus))).Message);
        rig.Rights.NoApprove.Add("sam:refunds.small");
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ApproveAsync(revert.Id, Principal.Human("sam")));
        Assert.Equal(ChangeSetStatus.Pending, (await rig.Service.ApproveAsync(revert.Id, Harness.Jordan)).Status);
    }

    [Fact]
    public async Task Taking_back_a_take_back_is_a_right_over_the_first_original_and_puts_it_in_force_again()
    {
        var rig = new Rig();
        var first = await rig.Applied();
        var revert = await rig.Service.ApproveAsync((await rig.Service.ProposeRevertAsync(first.Id, Harness.Priya)).Id, Harness.Marcus);
        rig.Rights.NoApprove.Add("marcus:refunds.small");
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ProposeRevertAsync(revert.Id, Harness.Marcus));

        var again = await rig.Service.ProposeRevertAsync(revert.Id, Harness.Priya);
        Assert.Equal(ChangeSetStatus.Applied, (await rig.Service.ApproveAsync(again.Id, Harness.Jordan)).Status);
        Assert.Equal(ChangeSetStatus.Reverted, rig.Get(revert.Id).Status);
        var back = rig.Get(first.Id);
        Assert.Equal((ChangeSetStatus.Applied, $"In force again: {revert.Id} was taken back by {again.Id}."), (back.Status, back.StatusReason));
        Assert.Equal("in-force-again", StatusReasons.Of(back)?.Code);
        Assert.Equal("Reinstated", (await rig.Store.GetAuditAsync(first.Id, default)).Last().Event);
    }

    [Theory]
    [InlineData("priya", "The person who asked no longer has the right to, so nothing was applied.")]
    [InlineData("marcus", "marcus, who approved it, no longer has the right to, so nothing was applied.")]
    public async Task Rights_lost_before_the_take_back_is_applied_fail_it_and_leave_the_original(string who, string reason)
    {
        var rig = new Rig(autoApply: false);
        var original = await rig.Service.ApplyAsync((await rig.Applied()).Id, Harness.Jordan);
        Assert.Equal(ChangeSetStatus.Applied, original.Status);
        var revert = await rig.Service.ProposeRevertAsync(original.Id, Harness.Priya);
        await rig.Service.ApproveAsync(revert.Id, Harness.Marcus);
        rig.Rights.NoApprove.Add($"{who}:refunds.small");
        var failed = await rig.Service.ApplyAsync(revert.Id);
        Assert.Equal((ChangeSetStatus.Failed, reason), (failed.Status, failed.StatusReason));
        Assert.Equal(ChangeSetStatus.Applied, rig.Get(original.Id).Status);
    }

    [Fact]
    public async Task An_approver_who_cannot_see_every_entity_or_row_is_not_counted()
    {
        var rig = new Rig();
        var cs = await rig.Service.ProposeAsync(rig.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        rig.Rights.Hidden.Add("priya:Order");
        Assert.Equal("priya cannot see every change; the approval is not accepted.",
            (await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ApproveAsync(cs.Id, Harness.Priya))).Message);
        rig.Rights.SeesRows = false;
        Assert.Equal("jordan cannot see every row this change touches; the approval is not accepted.",
            (await Assert.ThrowsAsync<VetoableForbiddenException>(() => rig.Service.ApproveAsync(cs.Id, Harness.Jordan))).Message);
        Assert.Equal(cs, rig.Get(cs.Id));
        rig.Rights.SeesRows = true; // (what the button and the lists see of rows is RowScopeReadTests: this domain's diffs are empty)
    }
}
