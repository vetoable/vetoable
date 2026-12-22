namespace Vetoable.Core.Tests;

/// <summary>
/// The reference store keeps the same promises as the database store (ADR 0001, ADR 0016 §1): one audit sequence with a hash
/// chain per change, versions that grow by one, no duplicate ids, and lists in a fixed order.
/// </summary>
public class InMemoryStoreTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static ChangeSet Cs(string key = "7", int minutes = 0, ChangeSetStatus status = ChangeSetStatus.Pending, string author = "sam") => new()
    {
        Id = Guid.NewGuid(), Version = 1, Status = status, Author = Principal.Human(author), Initiator = InitiatorKind.Human,
        Action = new ActionCall("a", "s", "{}"), Diff = new Diff([new EntityChange("Order", key, key.StartsWith('+') ? ChangeKind.Added : ChangeKind.Modified, [])], []), // "+n" names a row the change creates
        Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = T0.AddMinutes(minutes), ExpiresAtUtc = T0.AddDays(1),
    };

    private static AuditDraft A(ChangeSet cs, string evt) => new(cs.Id, evt, "sam", T0, "{}");

    private static async Task Insert(InMemoryChangeSetStore store, ChangeSet cs) =>
        await store.InsertAsync(cs, A(cs, "Proposed"), [ChangeSetEvent.For(cs, A(cs, "Proposed"))], default);

    private static Task<bool> Next(InMemoryChangeSetStore store, ChangeSet cs, long expected, long version) =>
        store.TryUpdateAsync(cs with { Version = version }, expected, A(cs, "Approved"), [ChangeSetEvent.For(cs with { Version = version }, A(cs, "Approved"))], default);

    [Fact]
    public async Task Audit_numbers_grow_by_one_and_each_entry_chains_to_its_own_change()
    {
        var store = new InMemoryChangeSetStore();
        Assert.Equal(0, await store.GetAuditHeadAsync(default));
        var (a, b) = (Cs(), Cs());
        await Insert(store, a);
        await Insert(store, b);
        Assert.True(await Next(store, a, 1, 2));

        var log = await store.GetAuditAsync(default);
        Assert.Equal([1L, 2L, 3L], log.Select(e => e.Seq));
        Assert.Equal(3, await store.GetAuditHeadAsync(default));
        Assert.Equal(AuditChain.Genesis, log[0].PrevHash);
        Assert.Equal(AuditChain.Genesis, log[1].PrevHash); // b's chain starts afresh
        Assert.Equal(log[0].Hash, log[2].PrevHash);       // a's second entry follows a's first, not b's
        Assert.Equal(AuditChain.Hash(log[0].Hash, 3, A(a, "Approved")), log[2].Hash);
        Assert.Equal([1L, 3L], (await store.GetAuditAsync(a.Id, default)).Select(e => e.Seq));
    }

    [Fact]
    public async Task A_version_must_be_the_one_read_and_grow_by_exactly_one()
    {
        var store = new InMemoryChangeSetStore();
        var cs = Cs();
        await Insert(store, cs);
        Assert.False(await Next(store, cs, 2, 3));                       // someone else's version
        Assert.False(await Next(store, Cs(), 1, 2));                     // no such change
        await Assert.ThrowsAsync<InvalidOperationException>(() => Next(store, cs, 1, 3));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Next(store, cs, 1, 1));
        Assert.Equal(1, (await store.GetAsync(cs.Id, default))!.Version);
        Assert.Single(await store.GetAuditAsync(default));

        Assert.True(await Next(store, cs, 1, 2));
        Assert.Equal(2, (await store.GetAsync(cs.Id, default))!.Version);
        Assert.Equal([2L], (await store.GetEventsAsync(cs.Id, 1, default)).Select(e => e.Version));
        Assert.Equal([1L, 2L], (await store.GetEventsAsync(cs.Id, 0, default)).Select(e => e.Version));
    }

    [Fact]
    public async Task The_same_id_cannot_be_stored_twice()
    {
        var store = new InMemoryChangeSetStore();
        var cs = Cs();
        await Insert(store, cs);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Insert(store, cs with { Status = ChangeSetStatus.Approved }));
        Assert.Equal(ChangeSetStatus.Pending, (await store.GetAsync(cs.Id, default))!.Status);
        Assert.Single(await store.GetAuditAsync(default));
        Assert.Single(store.Events);
    }

    [Fact]
    public async Task A_change_inserted_with_another_is_written_only_if_the_other_is_still_as_read()
    {
        var store = new InMemoryChangeSetStore();
        var original = Cs();
        await Insert(store, original);
        var revert = Cs("8");
        Task<bool> With(ChangeSet cs, ChangeSet other, long expected) => store.TryInsertWithAsync(cs, A(cs, "Proposed"), [],
            other, expected, A(other, "RevertProposed"), [ChangeSetEvent.For(other, A(other, "RevertProposed"))], default);

        Assert.False(await With(revert, original with { Version = 3 }, 2));
        Assert.False(await With(revert, Cs() with { Version = 2 }, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => With(revert, original with { Version = 3 }, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => With(original, original with { Version = 2 }, 1));
        Assert.Null(await store.GetAsync(revert.Id, default));
        Assert.Equal(1, (await store.GetAsync(original.Id, default))!.Version);

        Assert.True(await With(revert, original with { Version = 2 }, 1));
        Assert.Equal(2, (await store.GetAsync(original.Id, default))!.Version);
        Assert.NotNull(await store.GetAsync(revert.Id, default));
        Assert.Equal(["Proposed", "RevertProposed", "Proposed"], (await store.GetAuditAsync(default)).Select(e => e.Event));
        var byRecord = await store.ListPageAsync(new([ChangeSetStatus.Pending], 10, Record: new RecordRef("Order", "8")), default);
        Assert.Equal([revert.Id], byRecord.Select(c => c.Id));
    }

    [Fact]
    public async Task Records_are_found_by_the_proposed_rows_and_the_applied_rows_but_not_by_a_new_rows_placeholder()
    {
        var store = new InMemoryChangeSetStore();
        var cs = Cs("+1");
        await Insert(store, cs);
        Assert.Empty(await store.ListPageAsync(new([ChangeSetStatus.Pending], 10, Record: new RecordRef("Order", "+1")), default));
        var applied = cs with { Version = 2, AppliedDiff = new Diff([new EntityChange("Order", "41", ChangeKind.Added, [])], []) };
        Assert.True(await store.TryUpdateAsync(applied, 1, A(cs, "Applied"), [], default));
        Assert.Equal([cs.Id], (await store.ListPageAsync(new([ChangeSetStatus.Pending], 10, Record: new RecordRef("Order", "41")), default)).Select(c => c.Id));
        Assert.Equal([1L, 2L], (await store.GetAuditPageAsync(new AuditPageQuery(10, Record: new RecordRef("Order", "41")), default)).Select(e => e.Seq));
        Assert.Empty(await store.GetAuditPageAsync(new AuditPageQuery(10, Record: new RecordRef("Order", "42")), default));
    }

    [Fact]
    public async Task Pages_are_newest_first_ties_by_id_and_continue_after_the_cursor()
    {
        var store = new InMemoryChangeSetStore();
        var old = Cs(minutes: 0);
        var tie = new[] { Cs(minutes: 5), Cs(minutes: 5) }.OrderBy(c => c.Id).ToArray();
        var mine = Cs(minutes: 9, author: "priya");
        var done = Cs(minutes: 10, status: ChangeSetStatus.Applied);
        foreach (var cs in new[] { old, tie[1], mine, tie[0], done }) await Insert(store, cs);

        var all = await store.ListPageAsync(new([ChangeSetStatus.Pending], 10), default);
        Assert.Equal([mine.Id, tie[0].Id, tie[1].Id, old.Id], all.Select(c => c.Id));
        var after = await store.ListPageAsync(new([ChangeSetStatus.Pending], 2, ChangeSetCursor.Of(tie[0])), default);
        Assert.Equal([tie[1].Id, old.Id], after.Select(c => c.Id));
        var priya = await store.ListPageAsync(new([ChangeSetStatus.Pending], 10, AuthorSubject: Principal.Human("priya").Via(Principal.Agent("agent:x"))), default);
        Assert.Equal([mine.Id], priya.Select(c => c.Id));
        Assert.Empty(await store.ListPageAsync(new([ChangeSetStatus.Pending], 10, AuthorSubject: Principal.Agent("priya")), default));

        Assert.Equal([done.Id, mine.Id], (await store.ListAsync([ChangeSetStatus.Pending, ChangeSetStatus.Applied], 2, default)).Select(c => c.Id));
    }

    [Fact]
    public async Task Due_are_the_expired_waiting_ones_and_the_approved_ones_whose_retry_time_came()
    {
        var store = new InMemoryChangeSetStore();
        var now = T0.AddDays(1);
        var expired = Cs() with { ExpiresAtUtc = now };
        var notYet = Cs() with { ExpiresAtUtc = now.AddTicks(1) };
        var retry = Cs(status: ChangeSetStatus.Approved) with { ApplyRequested = true, NextAttemptAtUtc = now, ExpiresAtUtc = now.AddDays(2) };
        var asap = Cs(status: ChangeSetStatus.Approved) with { ApplyRequested = true, ExpiresAtUtc = now.AddDays(3) };
        var later = Cs(status: ChangeSetStatus.Approved) with { ApplyRequested = true, NextAttemptAtUtc = now.AddTicks(1), ExpiresAtUtc = now.AddDays(1) };
        var notAsked = Cs(status: ChangeSetStatus.Approved) with { ExpiresAtUtc = now.AddDays(1) };
        var finished = Cs(status: ChangeSetStatus.Failed) with { ApplyRequested = true, ExpiresAtUtc = now.AddDays(-1) };
        foreach (var cs in new[] { asap, notYet, retry, later, notAsked, finished, expired }) await Insert(store, cs);

        Assert.Equal([expired.Id, retry.Id, asap.Id], (await store.ListDueAsync(now, 10, default)).Select(c => c.Id));
        Assert.Equal([expired.Id], (await store.ListDueAsync(now, 1, default)).Select(c => c.Id));
    }
}
