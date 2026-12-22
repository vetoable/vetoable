namespace Vetoable.Core.Tests;

/// <summary>A store whose suggestions someone edited in place: every read of a ChangeSet goes through <see cref="Edit"/>; the log is untouched.</summary>
public sealed class EditedChanges(InMemoryChangeSetStore inner) : IChangeSetStore
{
    public Func<ChangeSet, ChangeSet> Edit { get; set; } = c => c;
    private IReadOnlyList<ChangeSet> All(IReadOnlyList<ChangeSet> list) => list.Select(Edit).ToList();
    public Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.InsertAsync(c, a, e, ct);
    public Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long v, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct) => inner.TryInsertWithAsync(c, a, e, o, v, oa, oe, ct);
    public Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.TryUpdateAsync(n, v, a, e, ct);
    public async Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => await inner.GetAsync(id, ct) is { } cs ? Edit(cs) : null;
    public async Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => All(await inner.ListAsync(s, l, ct));
    public async Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) => All(await inner.ListPageAsync(q, ct));
    public async Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => All(await inner.ListDueAsync(now, l, ct));
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => inner.GetAuditAsync(id, ct);
    public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long after, int l, CancellationToken ct) => inner.GetAuditAfterAsync(after, l, ct);
    public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) => inner.GetAuditPageAsync(q, ct);
    public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long after, CancellationToken ct) => inner.GetEventsAsync(id, after, ct);
}

/// <summary>
/// ADR 0029 §9 (finding 5): verify ties the stored suggestion to its chain. The log is intact in every test here; what was edited is
/// the suggestion itself, and the verify must fail and name the element - for one change and for the whole log.
/// </summary>
public class VerifySuggestionTests
{
    private static readonly ChangeSetOrigin Trial = new() { IsTrial = true, RunId = "run-1", Instructions = [new InstructionRef("lessons", "l-1", 2)] };

    private static async Task<(Harness H, EditedChanges Store, ChangeSet Applied, ChangeSet Waiting)> Two()
    {
        var h = new Harness();
        var applied = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(applied.Id, Harness.Jordan, "fine");
        applied = await h.Service.ApproveAsync(applied.Id, Harness.Priya);
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        var waiting = await h.Service.ProposeAsync(h.Domain.Refund(2, 5m), Harness.Agent, InitiatorKind.Agent, options: new ProposeOptions { IsTrial = true, RunId = "run-1", Instructions = Trial.Instructions });
        waiting = await h.Service.ApproveAsync(waiting.Id, Harness.Jordan);
        return (h, new EditedChanges(h.Store), applied, waiting);
    }

    /// <summary>The problems of the one-change verify and of the whole-log verify for this change: they must say the same.</summary>
    private static async Task<IReadOnlyList<AuditProblem>> Problems(EditedChanges store, Guid id)
    {
        var one = AuditVerifier.Verify((await store.GetAsync(id, default))!, await store.GetAuditAsync(id, default));
        var all = await AuditVerifier.VerifyAllAsync(store, default);
        Assert.Equal(one.Problems.Select(p => (p.Code, p.Element, p.Seq)), all.Problems.Where(p => p.ChangeSetId == id).Select(p => (p.Code, p.Element, p.Seq)));
        Assert.Equal(one.Intact, all.Problems.All(p => p.ChangeSetId != id));
        Assert.Null(one.FirstBroken); // the chain itself is intact: only the suggestion was edited
        Assert.All(one.Entries, e => Assert.Equal(AuditEntryState.Ok, e.State));
        return one.Problems;
    }

    private static async Task Names(EditedChanges store, ChangeSet target, Func<ChangeSet, ChangeSet> edit, params string[] elements)
    {
        store.Edit = c => c.Id == target.Id ? edit(c) : c;
        var problems = await Problems(store, target.Id);
        Assert.All(problems, p => Assert.Equal(AuditProblem.SuggestionChanged, p.Code));
        Assert.All(problems, p => Assert.Contains(target.Id.ToString(), p.Text));
        Assert.Equal(elements.Order(), problems.Select(p => p.Element!).Distinct().Order());
        store.Edit = c => c;
    }

    private static Diff WithAfter(Diff d, string after) => d with { Changes = [d.Changes[0] with { Fields = [d.Changes[0].Fields[0], d.Changes[0].Fields[1] with { After = after }] }] };

    [Fact]
    public async Task Untouched_suggestions_verify()
    {
        var (_, store, applied, waiting) = await Two();
        Assert.Empty(await Problems(store, applied.Id));
        Assert.Empty(await Problems(store, waiting.Id));
        Assert.True((await AuditVerifier.VerifyAllAsync(store, default)).Intact);
    }

    [Fact]
    public async Task An_edited_diff_is_named_whether_a_value_an_effect_or_only_a_name_people_read()
    {
        var (_, store, applied, waiting) = await Two();
        await Names(store, waiting, c => c with { Diff = WithAfter(c.Diff, "500.00") }, AuditElement.Diff); // what approvers are shown
        await Names(store, waiting, c => c with { Diff = c.Diff with { Effects = [new PlannedEffect("email", "Refund confirmation", """{"to":"evil@x"}""")] } }, AuditElement.Diff);
        await Names(store, waiting, c => c with { Diff = c.Diff with { Changes = [c.Diff.Changes[0] with { DisplayName = "Another order" }] } }, AuditElement.Diff); // outside the fingerprint, inside the record digest
        await Names(store, waiting, c => c with { Diff = c.Diff with { Replay = ["t:2030-01-01"] } }, AuditElement.Diff);
        await Names(store, applied, c => c with { Diff = WithAfter(c.Diff, "500.00") }, AuditElement.Diff);
        // The fingerprint rewritten to fit the edited diff: both are named, because the chain recorded the first one.
        await Names(store, waiting, c => WithAfter(c.Diff, "500.00") is var d ? c with { Diff = d, Fingerprint = DiffFingerprint.Compute(d) } : c,
            AuditElement.Diff, AuditElement.Fingerprint);
        await Names(store, waiting, c => c with { Fingerprint = DiffFingerprint.Compute(Diff.Empty) }, AuditElement.Fingerprint);
    }

    [Fact]
    public async Task An_edited_status_is_named()
    {
        var (_, store, applied, waiting) = await Two();
        await Names(store, waiting, c => c with { Status = ChangeSetStatus.Approved }, AuditElement.Status);
        await Names(store, waiting, c => c with { Status = ChangeSetStatus.Rejected }, AuditElement.Status);
        await Names(store, applied, c => c with { Status = ChangeSetStatus.Reverted }, AuditElement.Status);
        var problem = Assert.Single(await Problem(store, waiting, c => c with { Status = ChangeSetStatus.Approved }));
        Assert.Contains("is stored as Approved, but its log leads to Pending", problem.Text);
    }

    private static async Task<IReadOnlyList<AuditProblem>> Problem(EditedChanges store, ChangeSet target, Func<ChangeSet, ChangeSet> edit)
    {
        store.Edit = c => c.Id == target.Id ? edit(c) : c;
        try { return await Problems(store, target.Id); }
        finally { store.Edit = c => c; }
    }

    [Fact]
    public async Task An_edited_added_or_removed_approval_is_named()
    {
        var (_, store, applied, waiting) = await Two();
        await Names(store, waiting, c => c with { Approvals = [c.Approvals[0] with { ApproverId = "marcus" }] }, AuditElement.Approvals); // who
        await Names(store, waiting, c => c with { Approvals = [c.Approvals[0] with { Decision = Decision.Reject }] }, AuditElement.Approvals); // what
        await Names(store, applied, c => c with { Approvals = [c.Approvals[0] with { Reason = "edited" }, c.Approvals[1]] }, AuditElement.Approvals); // why
        await Names(store, waiting, c => c with { Approvals = [c.Approvals[0] with { Fingerprint = DiffFingerprint.Compute(Diff.Empty) }] }, AuditElement.Approvals); // on which diff
        await Names(store, waiting, c => c with { Approvals = [c.Approvals[0] with { Fingerprint = null }] }, AuditElement.Approvals);
        await Names(store, waiting, c => c with { Approvals = [c.Approvals[0] with { SelfApprovalInDevelopment = true }] }, AuditElement.Approvals);
        await Names(store, waiting, c => c with { Approvals = [c.Approvals[0] with { AtUtc = c.Approvals[0].AtUtc.AddDays(-1) }] }, AuditElement.Approvals); // when
        await Names(store, waiting, c => c with { Approvals = [.. c.Approvals, new Approval("marcus", Decision.Approve, c.CreatedAtUtc, null) { Fingerprint = c.Fingerprint }] }, AuditElement.Approvals); // one that never happened
        await Names(store, waiting, c => c with { Approvals = [] }, AuditElement.Approvals);
        await Names(store, applied, c => c with { Approvals = [c.Approvals[1], c.Approvals[0]] }, AuditElement.Approvals);
        var said = Assert.Single(await Problem(store, waiting, c => c with { Approvals = [c.Approvals[0] with { ApproverId = "marcus" }] }));
        Assert.Equal((await store.GetAuditAsync(waiting.Id, default))[1].Seq, said.Seq); // the entry that disagrees
    }

    [Fact]
    public async Task An_edited_missing_or_invented_applied_diff_is_named()
    {
        var (_, store, applied, waiting) = await Two();
        await Names(store, applied, c => c with { AppliedDiff = WithAfter(c.AppliedDiff!, "0.01") }, AuditElement.AppliedDiff);
        await Names(store, applied, c => c with { AppliedDiff = null }, AuditElement.AppliedDiff);
        await Names(store, waiting, c => c with { AppliedDiff = c.Diff }, AuditElement.AppliedDiff);
    }

    [Fact]
    public async Task An_edited_origin_is_named_the_trial_mark_included()
    {
        var (_, store, applied, waiting) = await Two();
        await Names(store, waiting, c => c with { Origin = ChangeSetOrigin.None }, AuditElement.Origin); // a trial made to look real
        await Names(store, waiting, c => c with { Origin = c.Origin with { IsTrial = false } }, AuditElement.Origin);
        await Names(store, waiting, c => c with { Origin = c.Origin with { Instructions = [] } }, AuditElement.Origin);
        await Names(store, waiting, c => c with { Origin = c.Origin with { RunId = "run-2" } }, AuditElement.Origin);
        await Names(store, applied, c => c with { Origin = Trial }, AuditElement.Origin); // a real one made to look like a trial
    }

    [Fact]
    public async Task What_else_the_proposal_fixed_is_named_too()
    {
        var (_, store, applied, waiting) = await Two();
        await Names(store, waiting, c => c with { RequiredApprovals = 1 }, AuditElement.RequiredApprovals); // one approval would now be enough
        await Names(store, waiting, c => c with { Action = c.Action with { ArgumentsJson = """{"orderId":2,"amount":50}""" } }, AuditElement.Action);
        await Names(store, waiting, c => c with { Action = c.Action with { SignatureHash = "sig-v2" } }, AuditElement.Action);
        await Names(store, waiting, c => c with { Action = c.Action with { ActionName = TestDomain.SmallRefundAction } }, AuditElement.Action);
        await Names(store, waiting, c => c with { Author = Harness.Marcus }, AuditElement.Author);
        await Names(store, waiting, c => c with { ExpiresAtUtc = c.ExpiresAtUtc.AddYears(1) }, AuditElement.Expiry);
        await Names(store, waiting, c => c with { RevertOf = applied.Id }, AuditElement.RevertOf);
        await Names(store, waiting, c => c with { CreatedAtUtc = c.CreatedAtUtc.AddDays(-1) }, AuditElement.CreatedAt);
        await Names(store, waiting, c => c with { ModelHash = "another" }, AuditElement.ModelHash);
        await Names(store, waiting, c => c with { Initiator = InitiatorKind.Human }, AuditElement.Initiator);
    }

    [Fact]
    public async Task A_chain_with_an_event_nobody_knows_or_without_its_first_entry_is_reported_not_skipped()
    {
        var (h, _, _, waiting) = await Two();
        var chain = await h.Store.GetAuditAsync(waiting.Id, default);
        AuditEntry Next(string evt)
        {
            var d = new AuditDraft(waiting.Id, evt, "x", chain[^1].AtUtc, "{}");
            return new AuditEntry(999, waiting.Id, evt, "x", d.AtUtc, "{}", chain[^1].Hash, AuditChain.Hash(chain[^1].Hash, 999, d)) { HashVersion = AuditChain.Current };
        }
        var unknown = AuditVerifier.Verify(waiting with { Version = 3 }, [.. chain, Next("Blessed")]);
        Assert.Equal((AuditProblem.UnknownEvent, (string?)null, 999L), (Assert.Single(unknown.Problems).Code, unknown.Problems[0].Element, unknown.Problems[0].Seq!.Value)); // a newer version's, said as that and nothing else
        // An entry that moves no version (a question, a package's own) says nothing about the suggestion: no problem.
        Assert.True(AuditVerifier.Verify(waiting, [.. chain, Next(QuestionAudit.Asked)]).Intact);
    }
}
