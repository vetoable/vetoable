namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0029 §6-§8: an approval says what it approves and apply believes only approvals that do; self-approval is for Development and
/// is marked; rights are checked again inside the apply transaction; who may press Apply.
/// </summary>
public class ApprovalEvidenceTests
{
    private static ChangeSetService Service(IChangeSetStore store, TestDomain domain, TestAuthorizer auth, VetoableOptions options, IApplier? applier = null) =>
        new(store, domain, applier ?? domain, new DefaultApprovalPolicy(), auth, domain, new TestClock(), options,
            new AgentProfiles().Add(Harness.Agent.Id, [TestDomain.RefundAction, TestDomain.SmallRefundAction]));

    private static readonly VetoableOptions Manual = new() { AutoApplyOnFinalApproval = false };

    private static async Task<(ChangeSetService Service, EditedChanges Store, TestDomain Domain, TestAuthorizer Auth, ChangeSet Approved)> Approved(VetoableOptions? options = null)
    {
        var (domain, auth, memory) = (new TestDomain(), new TestAuthorizer(), new InMemoryChangeSetStore());
        var store = new EditedChanges(memory);
        var service = Service(store, domain, auth, options ?? Manual);
        var cs = await service.ProposeAsync(domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        await service.ApproveAsync(cs.Id, Harness.Jordan);
        cs = await service.ApproveAsync(cs.Id, Harness.Priya);
        Assert.Equal(ChangeSetStatus.Approved, cs.Status);
        return (service, store, domain, auth, cs);
    }

    [Fact]
    public async Task Every_decision_records_the_fingerprint_decided_on_and_one_time_with_its_audit_entry()
    {
        var h = new Harness(autoApply: false);
        h.Clock.UtcNow = h.Clock.UtcNow.AddTicks(7); // finer than a microsecond: the approval and the entry still agree
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        Assert.Equal(2, DiffFingerprint.VersionOf(cs.Fingerprint));
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan, "fine");
        cs = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        var rejected = await h.Service.ProposeAsync(h.Domain.Refund(2, 10m), Harness.Agent, InitiatorKind.Agent);
        rejected = await h.Service.RejectAsync(rejected.Id, Harness.Priya, "no");

        Assert.All(cs.Approvals.Concat(rejected.Approvals), a => Assert.False(a.SelfApprovalInDevelopment));
        Assert.All(cs.Approvals, a => Assert.Equal(cs.Fingerprint, a.Fingerprint));
        Assert.Equal(rejected.Fingerprint, rejected.Approvals.Single().Fingerprint); // a rejection too
        foreach (var (stored, entry) in cs.Approvals.Zip((await h.Store.GetAuditAsync(cs.Id, default)).Skip(1)))
        {
            Assert.Equal(cs.Fingerprint, AuditPayload.Text(entry.PayloadJson, "fingerprint")); // in the entry, so under its hash
            Assert.Equal(stored.AtUtc, entry.AtUtc); // finding 10: one time, not two
            Assert.Equal(0, stored.AtUtc.Ticks % 10);
        }
        Assert.Equal(cs.CreatedAtUtc, (await h.Store.GetAuditAsync(cs.Id, default))[0].AtUtc);
    }

    [Fact]
    public async Task Apply_refuses_when_an_approval_was_given_for_another_diff_even_though_the_status_says_approved()
    {
        var (service, store, domain, _, cs) = await Approved();
        // Another code path, or an edit in the database: the status is Approved, but one approval is for something else.
        store.Edit = c => c with { Approvals = [c.Approvals[0], c.Approvals[1] with { Fingerprint = DiffFingerprint.Compute(Diff.Empty) }] };
        var failed = await service.ApplyAsync(cs.Id, Harness.Marcus);
        Assert.Equal(ChangeSetStatus.Failed, failed.Status);
        Assert.Equal(StatusReasons.NotWhatTheLogSays([AuditElement.Approvals]), failed.StatusReason); // the log recorded what priya approved
        Assert.Equal("record-mismatch", StatusReasons.Of(failed)!.Value.Code);
        // The rule itself, for a store whose log says nothing about it: the approval is for another diff, and is named.
        var other = cs with { Approvals = [cs.Approvals[0], cs.Approvals[1] with { Fingerprint = DiffFingerprint.Compute(Diff.Empty) }] };
        Assert.Equal("priya", ApprovalEvidence.ForAnotherDiff(other)!.ApproverId);
        Assert.Null(ApprovalEvidence.ForAnotherDiff(cs));
        Assert.Equal("approval-mismatch", StatusReasons.Of(cs with { Status = ChangeSetStatus.Failed, StatusReason = StatusReasons.ApprovedAnotherChange("priya") })!.Value.Code);
        Assert.Equal(0, domain.AppliedMutations);
        Assert.Equal(0m, domain.Get(1).Refunded);
    }

    [Fact]
    public async Task An_approval_without_a_fingerprint_counts_only_for_a_version_1_fingerprint()
    {
        var (service, store, domain, _, cs) = await Approved();
        store.Edit = c => c with { Approvals = [c.Approvals[0], c.Approvals[1] with { Fingerprint = null }] }; // stripped: it must not fit a version 2 suggestion
        Assert.Equal(ChangeSetStatus.Failed, (await service.ApplyAsync(cs.Id, Harness.Marcus)).Status);
        Assert.Equal(0, domain.AppliedMutations);

        var old = cs with { Fingerprint = DiffFingerprint.Compute(cs.Diff, 1), Approvals = cs.Approvals.Select(a => a with { Fingerprint = null }).ToList() };
        Assert.Equal(2, ApprovalEvidence.Counted(old, selfApprovalAllowed: false).Count); // written before versions: they stand for the version 1 fingerprint
        Assert.Null(ApprovalEvidence.ForAnotherDiff(old));
        Assert.Empty(ApprovalEvidence.Counted(cs with { Approvals = old.Approvals }, selfApprovalAllowed: false));
    }

    [Fact]
    public async Task One_person_counts_once_and_the_authors_own_approval_never_counts_outside_the_development_switch()
    {
        var (service, store, domain, _, cs) = await Approved();
        store.Edit = c => c.Id != cs.Id ? c : c with { Approvals = [c.Approvals[0], c.Approvals[0]] }; // the same person twice
        Assert.Equal(ChangeSetStatus.Failed, (await service.ApplyAsync(cs.Id, Harness.Marcus)).Status); // not what the log says, and not two people either
        Assert.Single(ApprovalEvidence.Counted(cs with { Approvals = [cs.Approvals[0], cs.Approvals[0]] }, selfApprovalAllowed: false));

        var own = await service.ProposeAsync(domain.Refund(2, 10m), Harness.Marcus, InitiatorKind.Human);
        await service.ApproveAsync(own.Id, Harness.Jordan);
        // The author's own "approval", put there by an edit, with or without the mark: the switch is off, so it is not one.
        store.Edit = c => c.Id != own.Id ? c : c with
        {
            Status = ChangeSetStatus.Approved,
            Approvals = [c.Approvals[0], new Approval("marcus", Decision.Approve, c.CreatedAtUtc, null) { Fingerprint = c.Fingerprint, SelfApprovalInDevelopment = true }],
        };
        Assert.Equal("The author may apply only what others have fully approved.", await service.CannotApplyAsync(Harness.Marcus, (await store.GetAsync(own.Id, default))!));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ApplyAsync(own.Id, Harness.Marcus));
        Assert.Equal(ChangeSetStatus.Failed, (await service.ApplyAsync(own.Id, Harness.Priya)).Status);
        Assert.Equal(0, domain.AppliedMutations);
    }

    [Fact]
    public void Self_approval_switched_on_outside_development_stops_the_service_with_a_plain_message()
    {
        foreach (var environment in new[] { "Production", "Staging", "production" })
        {
            var options = new VetoableOptions { AllowSelfApprovalInDevelopment = true, EnvironmentName = environment };
            var ex = Assert.Throws<InvalidOperationException>(() => Service(new InMemoryChangeSetStore(), new TestDomain(), new TestAuthorizer(), options));
            Assert.Equal($"AllowSelfApprovalInDevelopment is on, but this is the '{environment}' environment. The author may approve their own suggestion only in Development; switch it off.", ex.Message);
            Assert.DoesNotMatch(@"(?i)\b(exception|null|stack|config(uration)? key)\b", ex.Message);
        }
        Assert.Null(new VetoableOptions { AllowSelfApprovalInDevelopment = true, EnvironmentName = "Development" }.SelfApprovalRefusal);
        Assert.Null(new VetoableOptions { AllowSelfApprovalInDevelopment = true, EnvironmentName = "development" }.SelfApprovalRefusal);
        Assert.Null(new VetoableOptions { EnvironmentName = "Production" }.SelfApprovalRefusal); // off: any environment
        // No host said: the host's own variables decide, and with none of them it is Production.
        var unset = new VetoableOptions { AllowSelfApprovalInDevelopment = true };
        Assert.Equal(unset.EffectiveEnvironment == "Development", unset.SelfApprovalRefusal is null);
    }

    [Fact]
    public async Task In_development_the_authors_own_decision_is_marked_in_the_approval_and_in_its_audit_entry_and_nobody_elses_is()
    {
        var (domain, memory) = (new TestDomain(), new InMemoryChangeSetStore());
        var service = Service(memory, domain, new TestAuthorizer(), new VetoableOptions { AllowSelfApprovalInDevelopment = true, EnvironmentName = "Development", AutoApplyOnFinalApproval = false });
        var cs = await service.ProposeAsync(domain.Refund(1, 10m), Harness.Jordan, InitiatorKind.Human);
        await service.ApproveAsync(cs.Id, Harness.Jordan); // their own
        cs = await service.ApproveAsync(cs.Id, Harness.Priya);
        Assert.Equal([true, false], cs.Approvals.Select(a => a.SelfApprovalInDevelopment));
        var chain = await memory.GetAuditAsync(cs.Id, default);
        Assert.Equal([true, false], chain.Skip(1).Select(e => AuditPayload.Flag(e.PayloadJson, "selfApprovalInDevelopment")!.Value));
        Assert.True(AuditVerifier.Verify(cs, chain).Intact);
        Assert.Equal(ChangeSetStatus.Approved, cs.Status); // with the switch on, in Development, it counts
        Assert.Null(await service.CannotApplyAsync(Harness.Jordan, cs));
        Assert.Equal(ChangeSetStatus.Applied, (await service.ApplyAsync(cs.Id, Harness.Jordan)).Status);

        // The same stored suggestion read by a service without the switch: the marked approval does not count there.
        var strict = Service(memory, domain, new TestAuthorizer(), Manual);
        Assert.Single(ApprovalEvidence.Counted(cs, selfApprovalAllowed: false));
        var again = await service.ProposeAsync(domain.Refund(2, 10m), Harness.Jordan, InitiatorKind.Human);
        await service.ApproveAsync(again.Id, Harness.Jordan);
        await service.ApproveAsync(again.Id, Harness.Priya);
        await Assert.ThrowsAsync<VetoableException>(() => strict.ApplyAsync(again.Id, Harness.Priya));
        var rejected = await service.ProposeAsync(domain.Refund(3, 10m), Harness.Jordan, InitiatorKind.Human);
        Assert.True((await service.RejectAsync(rejected.Id, Harness.Jordan, "changed my mind")).Approvals.Single().SelfApprovalInDevelopment);
    }

    /// <summary>An applier that lets something happen after the action ran and before the suggestion is recorded: inside the transaction.</summary>
    private sealed class Inside(TestDomain domain, Action meanwhile) : IApplier
    {
        public Task<ApplyOutcome> ApplyAsync(ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay, IReadOnlyList<Principal> approvers,
            Func<Diff, CancellationToken, Task<bool>> record, CancellationToken ct) =>
            domain.ApplyAsync(action, actingAs, expectedFingerprint, replay, approvers, (diff, token) => { meanwhile(); return record(diff, token); }, ct);
    }

    [Theory]
    [InlineData("priya", false)]
    [InlineData("agent:refunds", true)]
    public async Task A_right_lost_after_the_first_check_is_caught_inside_the_transaction_and_nothing_is_written(string who, bool author)
    {
        var (domain, auth, memory) = (new TestDomain(), new TestAuthorizer(), new InMemoryChangeSetStore());
        var plain = Service(memory, domain, auth, Manual);
        var cs = await plain.ProposeAsync(domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        await plain.ApproveAsync(cs.Id, Harness.Jordan);
        await plain.ApproveAsync(cs.Id, Harness.Priya);
        // The right goes away after apply's first check passed, while the action runs: before, this was applied.
        var service = Service(memory, domain, auth, Manual, new Inside(domain, () => auth.Revoked.Add(who)));
        var failed = await service.ApplyAsync(cs.Id, Harness.Marcus);
        Assert.Equal(ChangeSetStatus.Failed, failed.Status);
        Assert.Equal(author ? StatusReasons.AuthorLostRight : StatusReasons.ApproverLostRight(who), failed.StatusReason);
        Assert.Equal("no-permission", StatusReasons.Of(failed)!.Value.Code);
        Assert.Equal(0, domain.AppliedMutations); // rolled back: the data did not move
        Assert.Null(failed.AppliedDiff);
        var chain = await memory.GetAuditAsync(cs.Id, default);
        Assert.DoesNotContain(chain, e => e.Event == "Applied");
        Assert.Equal("Failed", chain[^1].Event);
        Assert.True(AuditVerifier.Verify(failed, chain).Intact);
    }

    [Fact]
    public async Task Who_may_press_apply_the_same_rights_as_approving_and_the_author_only_after_others_fully_approved()
    {
        var (service, _, domain, auth, cs) = await Approved();
        Assert.Equal("Only people may apply.", await service.CannotApplyAsync(Harness.Agent, cs));
        Assert.Equal("Only people may apply.", await service.CannotApplyAsync(Harness.Marcus.Via(Harness.Agent), cs));
        auth.Hidden.Add("marcus:Order"); // may approve, but cannot read what it changes: before, this person could apply
        Assert.Equal("marcus cannot see every change, so may not apply it.", await service.CannotApplyAsync(Harness.Marcus, cs));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ApplyAsync(cs.Id, Harness.Marcus));
        Assert.Equal(0, domain.AppliedMutations);
        auth.Hidden.Clear();
        auth.Revoked.Add("marcus");
        Assert.Equal($"marcus may not apply {cs.Id}.", await service.CannotApplyAsync(Harness.Marcus, cs));
        auth.Revoked.Clear();

        // The author: R2 forbids approving their own; applying what two others fully approved decides nothing, and is allowed.
        var own = await service.ProposeAsync(domain.Refund(2, 10m), Harness.Marcus, InitiatorKind.Human);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ApproveAsync(own.Id, Harness.Marcus));
        await service.ApproveAsync(own.Id, Harness.Jordan);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => service.ApplyAsync(own.Id, Harness.Marcus)); // one of two: not approved yet
        own = await service.ApproveAsync(own.Id, Harness.Priya);
        Assert.Null(await service.CannotApplyAsync(Harness.Marcus, own));
        var applied = await service.ApplyAsync(own.Id, Harness.Marcus);
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        Assert.DoesNotContain(applied.Approvals, a => a.ApproverId == "marcus"); // applied by the author, approved by others
    }

    [Fact]
    public async Task Only_the_author_withdraws_and_a_customer_or_an_agent_with_the_same_id_is_not_the_author()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m), Harness.Marcus, InitiatorKind.Human);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.WithdrawAsync(cs.Id, Principal.Customer("marcus")));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.WithdrawAsync(cs.Id, Principal.Agent("marcus")));
        Assert.Equal(ChangeSetStatus.Withdrawn, (await h.Service.WithdrawAsync(cs.Id, Harness.Marcus)).Status);
    }
}
