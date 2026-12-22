namespace Vetoable.Core.Tests;

/// <summary>Review E2A-1: an export and its verify describe one snapshot of the log, up to a head fixed at the start.</summary>
public class AuditSnapshotTests
{
    private static async Task<(Harness H, EditedLog Log)> Log(int changes)
    {
        var h = new Harness(autoApply: false);
        for (var i = 0; i < changes; i++)
        {
            var cs = await h.Service.ProposeAsync(h.Domain.Refund(1 + i % 5, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
            await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        }
        return (h, new EditedLog(h.Store));
    }

    [Fact]
    public async Task Settling_waits_for_an_entry_that_commits_late_below_the_head()
    {
        var (_, log) = await Log(2);
        var head = await log.GetAuditHeadAsync(default);
        var late = head - 1;
        var released = false;
        log.Edit = l => released ? l : l.Where(e => e.Seq != late).ToList(); // seq taken, not yet committed
        _ = Task.Delay(300).ContinueWith(_ => released = true);
        var open = await AuditVerifier.SettleAsync(log, head, TimeSpan.FromSeconds(2), default);
        Assert.Empty(open);
        Assert.True(released);
    }

    [Fact]
    public async Task A_gap_still_open_after_the_wait_is_taken_as_rolled_back_and_said()
    {
        var (_, log) = await Log(2);
        var head = await log.GetAuditHeadAsync(default);
        log.Edit = l => l.Where(e => e.Seq != 2).ToList();
        var started = DateTimeOffset.UtcNow;
        Assert.Equal([2L], await AuditVerifier.SettleAsync(log, head, TimeSpan.FromMilliseconds(300), default));
        Assert.True(DateTimeOffset.UtcNow - started >= TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public async Task A_permanent_gap_is_asked_again_by_its_own_numbers_not_by_a_full_pass_of_the_log()
    {
        var (_, log) = await Log(AuditVerifier.Page); // 1000 entries: two pages
        var head = await log.GetAuditHeadAsync(default);
        log.Edit = l => l.Where(e => e.Seq is not (7 or 8 or 900)).ToList(); // rolled back for good
        var reads = new List<AuditPageQuery>();
        var counting = new CountingLog(log, reads);
        Assert.Equal([7L, 8L, 900L], await AuditVerifier.SettleAsync(counting, head, TimeSpan.FromMilliseconds(500), default));
        var full = reads.Count(q => q.Limit == AuditVerifier.Page);
        Assert.Equal(2, full); // the one full pass: 1000 entries less 3, two pages
        Assert.True(reads.Count - full >= 2, "the gaps were asked again");
        Assert.All(reads.Where(q => q.Limit != AuditVerifier.Page), q => Assert.True(q.Limit <= 2)); // only the gap numbers
    }

    private sealed class CountingLog(IChangeSetStore inner, List<AuditPageQuery> reads) : IChangeSetStore
    {
        public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) { lock (reads) reads.Add(q); return inner.GetAuditPageAsync(q, ct); }
        public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
        public Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.InsertAsync(c, a, e, ct);
        public Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long v, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct) => inner.TryInsertWithAsync(c, a, e, o, v, oa, oe, ct);
        public Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.TryUpdateAsync(n, v, a, e, ct);
        public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => inner.ListAsync(s, l, ct);
        public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) => inner.ListPageAsync(q, ct);
        public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => inner.ListDueAsync(now, l, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => inner.GetAuditAsync(id, ct);
        public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long after, int l, CancellationToken ct) => inner.GetAuditAfterAsync(after, l, ct);
        public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long after, CancellationToken ct) => inner.GetEventsAsync(id, after, ct);
    }

    [Fact]
    public async Task Verify_up_to_a_head_checks_only_that_snapshot_and_a_chain_going_on_past_it_is_not_missing_entries()
    {
        var (h, log) = await Log(3);
        var head = await log.GetAuditHeadAsync(default);
        var first = h.Store.All().OrderBy(c => c.CreatedAtUtc).First();
        await h.Service.ApplyAsync(h.Store.All().First(c => c.Id != first.Id).Id, Harness.Marcus); // goes on past the head
        await h.Service.ProposeAsync(h.Domain.Refund(1, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent); // all past the head
        var snapshot = await AuditVerifier.VerifyAllAsync(log, default, upToSeq: head);
        Assert.True(snapshot.Intact, string.Join("; ", snapshot.Problems.Select(p => p.Text)));
        Assert.Equal(head, snapshot.Checked);
        Assert.Equal(head + 2, (await AuditVerifier.VerifyAllAsync(log, default)).Checked);
    }
}
