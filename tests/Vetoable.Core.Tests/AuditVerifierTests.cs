namespace Vetoable.Core.Tests;

/// <summary>A store whose log someone edited: every read of the audit goes through <see cref="Edit"/>.</summary>
public sealed class EditedLog(InMemoryChangeSetStore inner) : IChangeSetStore, IAuditChainHeads
{
    public Task<AuditChainHead?> GetChainHeadAsync(Guid id, CancellationToken ct) => inner.GetChainHeadAsync(id, ct); // the heads are as written
    public Task<IReadOnlyList<AuditChainHead>> GetChainHeadsAsync(long after, int limit, CancellationToken ct) => inner.GetChainHeadsAsync(after, limit, ct);
    public Func<IReadOnlyList<AuditEntry>, IReadOnlyList<AuditEntry>> Edit { get; set; } = l => l;
    public Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.InsertAsync(c, a, e, ct);
    public Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long v, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct) => inner.TryInsertWithAsync(c, a, e, o, v, oa, oe, ct);
    public Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.TryUpdateAsync(n, v, a, e, ct);
    public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
    public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => inner.ListAsync(s, l, ct);
    public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) => inner.ListPageAsync(q, ct);
    public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => inner.ListDueAsync(now, l, ct);
    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => Edit(await inner.GetAuditAsync(ct));
    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => Edit(await inner.GetAuditAsync(ct)).Where(e => e.ChangeSetId == id).ToList();
    public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long after, int l, CancellationToken ct) => AuditPosition.FromLogAsync(GetAuditAsync(ct), after, l);
    public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
    public async Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) =>
        Edit(await inner.GetAuditAsync(ct)).Where(q.Matches).OrderBy(e => e.Seq).Take(q.Limit).ToList();
    public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long after, CancellationToken ct) => inner.GetEventsAsync(id, after, ct);
}

/// <summary>ADR 0016 §4: verify of one change or of the whole log, in one pass over pages; the same answers as AuditChain.</summary>
public class AuditVerifierTests
{
    private static async Task<(Harness H, EditedLog Log, List<ChangeSet> Changes)> Log(int changes)
    {
        var h = new Harness(autoApply: false);
        var list = new List<ChangeSet>();
        for (var i = 0; i < changes; i++)
        {
            var cs = await h.Service.ProposeAsync(h.Domain.Refund(1 + i % 5, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
            if (i % 2 == 0) cs = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
            list.Add(cs);
        }
        return (h, new EditedLog(h.Store), list);
    }

    [Fact]
    public async Task An_untouched_log_is_intact_across_pages_and_one_change_shows_every_entry_ok()
    {
        var (_, log, changes) = await Log(AuditVerifier.Page + 7); // more than one page of entries and of changes
        var all = await AuditVerifier.VerifyAllAsync(log, default);
        Assert.True(all.Intact, string.Join("; ", all.Problems.Select(p => p.Text)));
        Assert.Equal((await log.GetAuditAsync(default)).Count, all.Checked);
        Assert.Empty(all.Entries);
        var one = AuditVerifier.Verify(changes[0], await log.GetAuditAsync(changes[0].Id, default));
        Assert.True(one.Intact);
        Assert.All(one.Entries, e => Assert.Equal(AuditEntryState.Ok, e.State));
        Assert.Equal(2, one.Entries.Count);
    }

    [Fact]
    public async Task An_edited_entry_breaks_its_chain_there_and_the_rest_of_it_is_unchecked()
    {
        var (_, log, changes) = await Log(3);
        var target = changes[0].Id;
        var first = (await log.GetAuditAsync(target, default))[0];
        log.Edit = l => l.Select(e => e.Seq == first.Seq ? e with { PayloadJson = "{\"amount\":1000}" } : e).ToList();
        var one = AuditVerifier.Verify(changes[0], await log.GetAuditAsync(target, default));
        Assert.False(one.Intact);
        Assert.Equal(first.Seq, one.FirstBroken);
        Assert.Equal([AuditEntryState.Broken, AuditEntryState.Unchecked], one.Entries.Select(e => e.State));
        Assert.Equal(AuditProblem.EntryChanged, Assert.Single(one.Problems).Code);
        var all = await AuditVerifier.VerifyAllAsync(log, default);
        Assert.Equal(first.Seq, all.FirstBroken);
        Assert.Equal(AuditChain.FindBreak(await log.GetAuditAsync(default)), all.FirstBroken); // the same answer as AuditChain
    }

    [Fact]
    public async Task A_missing_last_entry_and_an_entry_without_its_change_are_problems()
    {
        var (_, log, changes) = await Log(3);
        var approved = changes[0];
        var stray = Guid.NewGuid();
        var orphan = new AuditEntry(9999, stray, "Proposed", "x", DateTimeOffset.UnixEpoch, "{}", AuditChain.Genesis,
            AuditChain.Hash(AuditChain.Genesis, 9999, new AuditDraft(stray, "Proposed", "x", DateTimeOffset.UnixEpoch, "{}"))) { HashVersion = AuditChain.Current };
        log.Edit = l => l.Where(e => !(e.ChangeSetId == approved.Id && e.Event != "Proposed")).Append(orphan).ToList();
        var all = await AuditVerifier.VerifyAllAsync(log, default);
        Assert.False(all.Intact);
        Assert.Null(all.FirstBroken); // nothing edited: a deletion of the last entries is caught by the count
        Assert.Contains(all.Problems, p => p.Code == AuditProblem.EntriesMissing && p.ChangeSetId == approved.Id);
        Assert.Contains(all.Problems, p => p.Code == AuditProblem.EntryWithoutChange && p.ChangeSetId == stray);
        var one = AuditVerifier.Verify(approved, await log.GetAuditAsync(approved.Id, default));
        Assert.Equal(AuditProblem.EntriesMissing, Assert.Single(one.Problems).Code);
        Assert.NotNull(AuditChain.Verify(approved, await log.GetAuditAsync(default))); // as AuditChain says
    }
}
