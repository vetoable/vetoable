namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0029 §9: apply believes the chain, not the stored row. A row edited so that it agrees with itself (arguments, diff,
/// fingerprint, approvals) is refused before anything runs, ends as Failed with the parts named, and nothing is written. And
/// a verify sees a chain whose last entries were removed even when they move no version.
/// </summary>
public class ApplyAgainstTheLogTests
{
    private static async Task<(ChangeSetService Service, EditedChanges Store, InMemoryChangeSetStore Memory, TestDomain Domain, ChangeSet Approved)> Approved()
    {
        var (domain, memory) = (new TestDomain(), new InMemoryChangeSetStore());
        var store = new EditedChanges(memory);
        var service = new ChangeSetService(store, domain, domain, new DefaultApprovalPolicy(), new TestAuthorizer(), domain, new TestClock(),
            new VetoableOptions { AutoApplyOnFinalApproval = false }, new AgentProfiles().Add(Harness.Agent.Id, [TestDomain.RefundAction, TestDomain.SmallRefundAction]));
        var cs = await service.ProposeAsync(domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        await service.ApproveAsync(cs.Id, Harness.Jordan);
        cs = await service.ApproveAsync(cs.Id, Harness.Priya);
        return (service, store, memory, domain, cs);
    }

    /// <summary>The bigger refund the editor wants applied: its arguments, the diff a dry run of them gives, its fingerprint - all agreeing.</summary>
    private static async Task<ChangeSet> Bigger(TestDomain domain, ChangeSet cs)
    {
        var action = domain.Refund(1, 90m);
        var diff = await domain.DryRunAsync(action, cs.Author, default);
        var fingerprint = DiffFingerprint.Compute(diff);
        return cs with { Action = action, Diff = diff, Fingerprint = fingerprint, Approvals = cs.Approvals.Select(a => a with { Fingerprint = fingerprint }).ToList() };
    }

    public static TheoryData<string, string[]> Edits() => new()
    {
        { "arguments", [AuditElement.Action] },
        { "diff", [AuditElement.Diff] },
        { "fingerprint", [AuditElement.Fingerprint] },
        { "approval", [AuditElement.Approvals] },
        { "required", [AuditElement.RequiredApprovals] },
        { "everything, consistently", [AuditElement.Fingerprint, AuditElement.Diff, AuditElement.Approvals, AuditElement.Action] },
    };

    [Theory, MemberData(nameof(Edits))]
    public async Task A_stored_suggestion_edited_after_approval_is_refused_at_apply_and_nothing_is_written(string what, string[] elements)
    {
        var (service, store, memory, domain, cs) = await Approved();
        var bigger = await Bigger(domain, cs);
        store.Edit = c => what switch
        {
            "arguments" => c with { Action = bigger.Action },
            "diff" => c with { Diff = bigger.Diff },
            "fingerprint" => c with { Fingerprint = bigger.Fingerprint },
            "approval" => c with { Approvals = [c.Approvals[0], c.Approvals[1] with { ApproverId = "marcus" }] },
            "required" => c with { RequiredApprovals = 1 },
            _ => bigger with { Version = c.Version, Status = c.Status }, // before: this was applied (90, not the 10 two people approved), and only a later verify said so
        };
        var failed = await service.ApplyAsync(cs.Id, Harness.Marcus);
        Assert.Equal(ChangeSetStatus.Failed, failed.Status);
        Assert.Equal(StatusReasons.NotWhatTheLogSays(elements), failed.StatusReason);
        Assert.Equal("record-mismatch", StatusReasons.Of(failed)!.Value.Code);
        Assert.Equal(0, domain.AppliedMutations);
        Assert.Equal(0m, domain.Get(1).Refunded);
        var last = (await memory.GetAuditAsync(cs.Id, default))[^1];
        Assert.Equal("Failed", last.Event);
        Assert.Equal($"{{\"reason\":{CanonicalText.String(failed.StatusReason)},\"elements\":[{string.Join(",", elements.Select(CanonicalText.String))}]}}", last.PayloadJson); // named in the audit
        Assert.DoesNotContain(await memory.GetAuditAsync(cs.Id, default), e => e.Event == "Applied");
    }

    /// <summary>An applier in whose transaction the row is edited: after apply's first comparison, before the suggestion is recorded.</summary>
    private sealed class EditedInside(TestDomain domain, Action meanwhile) : IApplier
    {
        public Task<ApplyOutcome> ApplyAsync(ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay, IReadOnlyList<Principal> approvers,
            Func<Diff, CancellationToken, Task<bool>> record, CancellationToken ct) =>
            domain.ApplyAsync(action, actingAs, expectedFingerprint, replay, approvers, (diff, token) => { meanwhile(); return record(diff, token); }, ct);
    }

    [Fact]
    public async Task The_comparison_is_made_again_inside_the_transaction()
    {
        var (_, store, memory, domain, cs) = await Approved();
        var service = new ChangeSetService(store, domain, new EditedInside(domain, () => store.Edit = c => c with { RequiredApprovals = 1 }), new DefaultApprovalPolicy(),
            new TestAuthorizer(), domain, new TestClock(), new VetoableOptions { AutoApplyOnFinalApproval = false }, new AgentProfiles().Add(Harness.Agent.Id, [TestDomain.RefundAction]));
        var failed = await service.ApplyAsync(cs.Id, Harness.Marcus);
        Assert.Equal((ChangeSetStatus.Failed, StatusReasons.NotWhatTheLogSays([AuditElement.RequiredApprovals])), (failed.Status, failed.StatusReason));
        Assert.Equal(0, domain.AppliedMutations);
        Assert.Equal("Failed", (await memory.GetAuditAsync(cs.Id, default))[^1].Event);
    }

    [Fact]
    public async Task An_untouched_suggestion_applies_and_a_broken_or_short_chain_refuses_too()
    {
        var (service, _, _, domain, cs) = await Approved();
        Assert.Equal(ChangeSetStatus.Applied, (await service.ApplyAsync(cs.Id, Harness.Marcus)).Status);
        Assert.Equal(1, domain.AppliedMutations);

        var h = new Harness(autoApply: false);
        var log = new EditedLog(h.Store);
        var onLog = new ChangeSetService(log, h.Domain, h.Domain, new DefaultApprovalPolicy(), h.Auth, h.Domain, h.Clock, new VetoableOptions { AutoApplyOnFinalApproval = false }, h.Profiles);
        var edited = await onLog.ProposeAsync(h.Domain.Refund(2, 5m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await onLog.ApproveAsync(edited.Id, Harness.Priya);
        log.Edit = l => l.Select(e => e.ChangeSetId == edited.Id && e.Event == "Approved" ? e with { ActorId = "marcus" } : e).ToList(); // an entry of the log edited
        var failed = await onLog.ApplyAsync(edited.Id, Harness.Priya);
        Assert.Equal((ChangeSetStatus.Failed, StatusReasons.NotWhatTheLogSays([AuditProblem.EntryChanged])), (failed.Status, failed.StatusReason));
        Assert.Equal(0, h.Domain.AppliedMutations);
    }

    [Fact]
    public async Task A_verify_sees_the_last_entries_of_a_chain_removed_even_when_they_move_no_version_and_a_chain_removed_whole()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        var other = await h.Service.ProposeAsync(h.Domain.Refund(2, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        var questions = new InMemoryQuestionStore(h.Store);
        var q = new Question { Id = Guid.NewGuid(), ChangeSetId = cs.Id, AskedBy = "priya", AskedAtUtc = h.Clock.UtcNow, StatusAtAsk = cs.Status, Text = "why?" };
        await questions.AskAsync(q, new AuditDraft(cs.Id, QuestionAudit.Asked, "priya", h.Clock.UtcNow, AuditPayload.Question(q.Id)), default);
        var log = new EditedLog(h.Store);
        Assert.True((await AuditVerifier.VerifyAllAsync(log, default)).Intact);
        Assert.True((await AuditVerifier.VerifyAsync(log, cs, default)).Intact);
        Assert.Equal(new AuditChainHead(cs.Id, 2, 3), await h.Store.GetChainHeadAsync(cs.Id, default));

        // The question's entry removed: every hash still links and the version still matches - only the head knows.
        log.Edit = l => l.Where(e => e.Event != QuestionAudit.Asked).ToList();
        Assert.True(AuditVerifier.Verify(cs, await log.GetAuditAsync(cs.Id, default)).Intact); // the chain alone cannot tell
        var one = await AuditVerifier.VerifyAsync(log, cs, default);
        Assert.Equal((AuditProblem.EntriesMissing, cs.Id), (Assert.Single(one.Problems).Code, one.Problems[0].ChangeSetId));
        Assert.Contains("has 1 entries, but 2 were written", one.Problems[0].Text);
        var all = await AuditVerifier.VerifyAllAsync(log, default);
        Assert.Equal([(AuditProblem.EntriesMissing, cs.Id)], all.Problems.Select(p => (p.Code, p.ChangeSetId)));

        // A whole chain removed: said once (the suggestion's version already misses its entries).
        log.Edit = l => l.Where(e => e.ChangeSetId != other.Id).ToList();
        Assert.Single((await AuditVerifier.VerifyAllAsync(log, default)).Problems, p => p.Code == AuditProblem.EntriesMissing && p.ChangeSetId == other.Id);
        // A snapshot that ends before the chain's last entry does not call it short.
        log.Edit = l => l;
        Assert.True((await AuditVerifier.VerifyAllAsync(log, default, upToSeq: 2)).Intact);
    }
}
