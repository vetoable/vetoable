namespace Vetoable.Core.Tests;

/// <summary>ADR 0024 step 1: the review record counts each suggestion once, from stored change sets only.</summary>
public class ReviewRecordTests
{
    private const string Assistant = "agent:assistant", Hold = "orders.hold", Price = "prices.cut";
    private static readonly DateTimeOffset T = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly Principal ByAgent = Principal.Human("sam").Via(Principal.Agent(Assistant));
    private static readonly ReviewRecordQuery Month = new(T.AddDays(-30), T.AddDays(60));

    private static EntityChange Row(string entity, string key) => new(entity, key, ChangeKind.Modified, [new FieldChange("Status", "Open", "Held")]);

    private static ChangeSet Make(DateTimeOffset at, ChangeSetStatus status, string action = Hold, Principal? author = null, InitiatorKind by = InitiatorKind.Agent,
        string[]? orders = null, params Approval[] approvals) => new()
    {
        Id = Guid.NewGuid(), Version = 1, Status = status, Author = author ?? ByAgent, Initiator = by, Action = new ActionCall(action, "sig", "{}"),
        Diff = new Diff((orders ?? ["1"]).Select(o => Row("Order", o)).ToList(), []), Fingerprint = "f", RequiredApprovals = 1,
        CreatedAtUtc = at, ExpiresAtUtc = at.AddDays(7), Approvals = approvals,
    };

    private static ChangeSet Person(DateTimeOffset at, ChangeSetStatus status = ChangeSetStatus.Applied, string action = Hold, params string[] orders) =>
        Make(at, status, action, Principal.Human("jordan"), InitiatorKind.Human, orders.Length == 0 ? null : orders);

    private static Approval No(DateTimeOffset at, string? reason = "Too early") => new("priya", Decision.Reject, at, reason);

    private static async Task<InMemoryChangeSetStore> Store(params ChangeSet[] all)
    {
        var store = new InMemoryChangeSetStore();
        foreach (var cs in all) await store.InsertAsync(cs, new AuditDraft(cs.Id, "Proposed", "sam", cs.CreatedAtUtc, "{}"), [], default);
        return store;
    }

    private static async Task<ReviewRow> One(IChangeSetStore store, ReviewRecordQuery? q = null) => Assert.Single(await ReviewRecord.ReadAsync(store, q ?? Month, default));

    [Fact]
    public async Task Every_outcome_has_its_own_count_and_pending_is_not_decided()
    {
        var store = await Store(
            Make(T, ChangeSetStatus.Applied), Make(T, ChangeSetStatus.Reverted), Make(T, ChangeSetStatus.Rejected, approvals: No(T)),
            Make(T, ChangeSetStatus.Withdrawn), Make(T, ChangeSetStatus.Expired), Make(T, ChangeSetStatus.Stale), Make(T, ChangeSetStatus.Failed),
            Make(T, ChangeSetStatus.Pending), Make(T, ChangeSetStatus.Approved));
        var row = await One(store);
        Assert.Equal((Assistant, Hold), (row.Agent, row.Action));
        Assert.Equal((1, 1, 1, 1, 2, 1, 2), (row.Applied, row.TakenBack, row.Rejected, row.Withdrawn, row.Expired, row.Failed, row.Waiting));
        Assert.Equal((9, 7), (row.Suggested, row.Decided)); // pending and approved-not-yet-applied are not decided
        Assert.Equal(1.0 / 7, row.RightFirstTime);
    }

    [Fact]
    public async Task Nothing_decided_has_no_rate_and_a_rate_is_applied_over_decided()
    {
        Assert.Null((await One(await Store(Make(T, ChangeSetStatus.Pending)))).RightFirstTime);
        var four = await One(await Store(Make(T, ChangeSetStatus.Applied), Make(T, ChangeSetStatus.Applied), Make(T, ChangeSetStatus.Applied), Make(T, ChangeSetStatus.Reverted),
            Make(T, ChangeSetStatus.Pending)));
        Assert.Equal(0.75, four.RightFirstTime); // 3 applied and not taken back, of 4 decided
    }

    [Fact]
    public async Task A_suggestion_seen_twice_in_the_pages_or_with_two_rejections_counts_once()
    {
        var twice = Make(T, ChangeSetStatus.Rejected, approvals: [No(T.AddHours(1)), No(T.AddHours(2), "Still no")]); // a retried reject writes a second decision
        var store = await Store(twice, Make(T.AddMinutes(1), ChangeSetStatus.Applied));
        var row = await One(new OverlappingPages(store));
        Assert.Equal((1, 1, 2), (row.Rejected, row.Applied, row.Suggested));
        Assert.Equal(["Still no"], row.Rejections.Select(r => r.Reason)); // one reason: the last decision
    }

    [Fact]
    public async Task A_real_flow_counts_each_suggestion_once_and_a_take_back_is_taken_back_not_applied()
    {
        var domain = new TestDomain();
        var h = new Harness(revertPlanner: new Planner(domain));
        var kept = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        var back = await h.Service.ProposeAsync(h.Domain.Refund(2, 10m), Harness.Agent, InitiatorKind.Agent);
        foreach (var id in new[] { kept.Id, back.Id })
        {
            await h.Service.ApproveAsync(id, Harness.Jordan);
            await h.Service.ApproveAsync(id, Harness.Priya);
        }
        await Assert.ThrowsAnyAsync<Exception>(() => h.Service.ApproveAsync(kept.Id, Harness.Priya)); // a retried approve changes nothing
        var revert = await h.Service.ProposeRevertAsync(back.Id, Harness.Marcus);
        await h.Service.ApproveAsync(revert.Id, Harness.Jordan);
        await h.Service.ApproveAsync(revert.Id, Harness.Priya);
        Assert.Equal(ChangeSetStatus.Reverted, (await h.Store.GetAsync(back.Id, default))!.Status);
        var rejected = await h.Service.ProposeAsync(h.Domain.Refund(3, 10m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.RejectAsync(rejected.Id, Harness.Priya, "Not for this customer");
        var withdrawn = await h.Service.ProposeAsync(h.Domain.Refund(4, 10m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.WithdrawAsync(withdrawn.Id, Harness.Agent);

        var row = await One(h.Store, new ReviewRecordQuery(h.Clock.UtcNow.AddDays(-1), h.Clock.UtcNow.AddDays(1)));
        Assert.Equal((1, 1, 1, 1), (row.Applied, row.TakenBack, row.Rejected, row.Withdrawn));
        Assert.Equal(4, row.Suggested); // the take-back itself is not a suggestion of the agent
        Assert.Equal(["Not for this customer"], row.Rejections.Select(r => r.Reason));
    }

    private sealed class Planner(TestDomain domain) : IRevertPlanner
    {
        public ActionCall Plan(ChangeSet original) => domain.Refund(5, 1m);
    }

    [Fact]
    public async Task Redone_counts_a_persons_applied_suggestion_of_the_same_action_on_the_same_record_up_to_seven_days_after()
    {
        var no = Make(T, ChangeSetStatus.Rejected, orders: ["10", "11"], approvals: No(T.AddHours(1)));
        var rejectedAt = T.AddHours(1);
        var store = await Store(no, Person(rejectedAt + TimeSpan.FromDays(7), orders: "11")); // the last moment of the window: in
        Assert.Equal(1, (await One(store)).Redone);

        var late = await Store(no, Person(rejectedAt + TimeSpan.FromDays(7) + TimeSpan.FromTicks(1), orders: "11"));
        Assert.Equal(0, (await One(late)).Redone); // one tick past 7 days
        var before = await Store(no, Person(rejectedAt - TimeSpan.FromTicks(1), orders: "11"));
        Assert.Equal(0, (await One(before)).Redone); // made before the no, so not "then"
    }

    [Theory]
    [InlineData("other record")]
    [InlineData("other action")]
    [InlineData("not applied")]
    [InlineData("made by the agent")]
    [InlineData("a person through an agent")]
    [InlineData("a take back")]
    public async Task Redone_does_not_count_what_is_not_a_persons_own_applied_suggestion_of_the_same_action_on_the_same_records(string what)
    {
        var no = Make(T, ChangeSetStatus.Rejected, orders: ["10"], approvals: No(T));
        var day = T.AddDays(1);
        var other = what switch
        {
            "other record" => Person(day, orders: "99"),
            "other action" => Person(day, action: Price, orders: "10"),
            "not applied" => Person(day, ChangeSetStatus.Pending, orders: "10"),
            "made by the agent" => Make(day, ChangeSetStatus.Applied, orders: ["10"]),
            "a person through an agent" => Make(day, ChangeSetStatus.Applied, author: ByAgent, by: InitiatorKind.Human, orders: ["10"]),
            _ => Person(day, orders: "10") with { RevertOf = Guid.NewGuid() },
        };
        Assert.Equal(0, (await One(await Store(no, other), new ReviewRecordQuery(T.AddDays(-1), T.AddDays(1)) with { Action = Hold })).Redone);
    }

    [Fact]
    public async Task A_rejection_is_redone_once_however_many_people_redid_it_and_only_its_own_rejection_counts()
    {
        var first = Make(T, ChangeSetStatus.Rejected, orders: ["10"], approvals: No(T));
        var second = Make(T.AddDays(20), ChangeSetStatus.Rejected, orders: ["20"], approvals: No(T.AddDays(20)));
        var store = await Store(first, second, Person(T.AddDays(1), orders: "10"), Person(T.AddDays(2), orders: "10"));
        var row = await One(store);
        Assert.Equal((2, 1), (row.Rejected, row.Redone));
    }

    [Fact]
    public async Task The_window_the_agent_and_the_action_filter_what_is_counted_and_a_persons_own_change_is_no_suggestion()
    {
        var other = Principal.Human("nora").Via(Principal.Agent("agent:pricing"));
        var store = await Store(Make(T, ChangeSetStatus.Applied), Make(T.AddDays(-31), ChangeSetStatus.Applied), Make(T, ChangeSetStatus.Applied, Price),
            Make(T, ChangeSetStatus.Rejected, author: other, approvals: No(T)), Person(T));
        var all = await ReviewRecord.ReadAsync(store, Month, default);
        Assert.Equal([("agent:assistant", Hold, 1), ("agent:assistant", Price, 1), ("agent:pricing", Hold, 0)], all.Select(r => (r.Agent, r.Action, r.Applied)));
        Assert.Equal([("agent:pricing", Hold)], (await ReviewRecord.ReadAsync(store, Month with { Agent = "agent:pricing" }, default)).Select(r => (r.Agent, r.Action)));
        Assert.Equal([Price], (await ReviewRecord.ReadAsync(store, Month with { Action = Price }, default)).Select(r => r.Action));
    }

    [Fact]
    public async Task Reasons_are_newest_first_by_when_they_were_said_and_a_blank_one_is_not_listed()
    {
        var store = await Store(
            Make(T, ChangeSetStatus.Rejected, approvals: No(T.AddDays(3), "Newest said")), Make(T.AddDays(1), ChangeSetStatus.Rejected, approvals: No(T.AddDays(1), "Oldest said")),
            Make(T.AddDays(2), ChangeSetStatus.Rejected, approvals: No(T.AddDays(2), "  ")), Make(T.AddDays(2), ChangeSetStatus.Rejected, approvals: No(T.AddDays(2), null)));
        var row = await One(store);
        Assert.Equal(["Newest said", "Oldest said"], row.Rejections.Select(r => r.Reason));
        Assert.Equal(4, row.Rejected); // a rejection without words still counts
    }

    [Fact]
    public async Task More_than_a_page_of_suggestions_and_of_rejections_are_counted_exactly()
    {
        var all = new List<ChangeSet>();
        for (var i = 0; i < 450; i++) all.Add(Make(T.AddSeconds(i), i % 3 == 0 ? ChangeSetStatus.Applied : ChangeSetStatus.Pending));
        for (var i = 0; i < 90; i++) // more than two batches of redo lookups
        {
            all.Add(Make(T.AddMinutes(i), ChangeSetStatus.Rejected, orders: [$"r{i}"], approvals: No(T.AddMinutes(i))));
            if (i % 2 == 0) all.Add(Person(T.AddMinutes(i + 1), orders: $"r{i}"));
        }
        var row = await One(await Store(all.ToArray()));
        Assert.Equal((150, 300, 90, 45), (row.Applied, row.Waiting, row.Rejected, row.Redone));
    }

    [Fact]
    public async Task A_store_that_ignores_the_window_and_the_records_is_slow_not_wrong()
    {
        var no = Make(T, ChangeSetStatus.Rejected, orders: ["10"], approvals: No(T));
        var inTime = Person(T.AddDays(1), orders: "10");
        var elsewhere = Person(T.AddDays(1), orders: "99"); // what an ignored AnyRecord lets through
        var tooLate = Person(T.AddDays(9), orders: "10"); // what an ignored ToUtc lets through
        var old = Make(T.AddDays(-90), ChangeSetStatus.Applied); // outside the window: an ignored FromUtc
        var store = new IgnoresNewFields(await Store(no, inTime, elsewhere, tooLate, old));
        var row = Assert.Single(await ReviewRecord.ReadAsync(store, new ReviewRecordQuery(T.AddDays(-1), T.AddDays(2)), default));
        Assert.Equal((1, 0, 1), (row.Rejected, row.Applied, row.Redone)); // the old one is not counted; the redo is found once
        Assert.Equal(0, (await One(new IgnoresNewFields(await Store(no, elsewhere, tooLate)), new ReviewRecordQuery(T.AddDays(-1), T.AddDays(2)))).Redone);
    }

    [Fact]
    public async Task A_cancelled_read_stops()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var store = await Store(Make(T, ChangeSetStatus.Applied));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReviewRecord.ReadAsync(store, Month, cts.Token));
    }

    /// <summary>A custom store that knows nothing of FromUtc, ToUtc and AnyRecord: it pages, and that is all.</summary>
    private sealed class IgnoresNewFields(InMemoryChangeSetStore inner) : IChangeSetStore
    {
        public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) =>
            inner.ListPageAsync(q with { FromUtc = null, ToUtc = null, AnyRecord = null }, ct);
        public Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.InsertAsync(c, a, e, ct);
        public Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.TryUpdateAsync(n, v, a, e, ct);
        public Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long ov, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct) => inner.TryInsertWithAsync(c, a, e, o, ov, oa, oe, ct);
        public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => inner.ListAsync(s, l, ct);
        public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => inner.ListDueAsync(now, l, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => inner.GetAuditAsync(id, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) => inner.GetAuditPageAsync(q, ct);
        public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
        public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long v, CancellationToken ct) => inner.GetEventsAsync(id, v, ct);
        public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long a, int l, CancellationToken ct) => inner.GetAuditAfterAsync(a, l, ct);
    }

    /// <summary>A store whose pages overlap: every page is read again from its second item (a replayed read must not double a count).</summary>
    private sealed class OverlappingPages(InMemoryChangeSetStore inner) : IChangeSetStore
    {
        public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) => inner.ListPageAsync(q, ct).ContinueWith(t =>
            (IReadOnlyList<ChangeSet>)t.Result.Concat(t.Result).ToList(), ct);
        public Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.InsertAsync(c, a, e, ct);
        public Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.TryUpdateAsync(n, v, a, e, ct);
        public Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long ov, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct) => inner.TryInsertWithAsync(c, a, e, o, ov, oa, oe, ct);
        public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => inner.ListAsync(s, l, ct);
        public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => inner.ListDueAsync(now, l, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => inner.GetAuditAsync(id, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) => inner.GetAuditPageAsync(q, ct);
        public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
        public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long v, CancellationToken ct) => inner.GetEventsAsync(id, v, ct);
        public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long a, int l, CancellationToken ct) => inner.GetAuditAfterAsync(a, l, ct);
    }
}
