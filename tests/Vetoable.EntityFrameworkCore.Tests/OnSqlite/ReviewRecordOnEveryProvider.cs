// The SQLite cases of tests/Vetoable.Matrix.Tests/ReviewRecordOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>ADR 0024 step 1: the store reads what the review record needs - a window, any of some records - the same on SQLite, PostgreSQL, SQL Server and in memory.</summary>
[Collection("sqlite-db")]
public class ReviewRecordOnEveryProvider(Databases dbs)
{
    private static readonly DateTimeOffset T = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly Principal Sam = Principal.Human("sam").Via(Principal.Agent("agent:assistant")), Jordan = Principal.Human("jordan");
    private static readonly ChangeSetStatus[] Any = Enum.GetValues<ChangeSetStatus>();

    private static EntityChange Row(string entity, string key) => new(entity, key, ChangeKind.Modified, [new FieldChange("Status", "Open", "Held")]);

    private static ChangeSet Change(DateTimeOffset at, ChangeSetStatus status, string action, Principal author, InitiatorKind by, string[] orders, params Approval[] approvals) => new()
    {
        Id = Guid.NewGuid(), Version = 1, Status = status, Author = author, Initiator = by, Action = new ActionCall(action, "sig", "{}"),
        Diff = new Diff(orders.Select(o => Row("Order", o)).ToList(), []), Fingerprint = "f", RequiredApprovals = 1,
        CreatedAtUtc = at, ExpiresAtUtc = at.AddDays(7), Approvals = approvals,
    };

    private static async Task Put(IChangeSetStore store, ChangeSet cs) =>
        await store.InsertAsync(cs, new AuditDraft(cs.Id, "Proposed", "sam", cs.CreatedAtUtc, "{}"), [], default);

    private static async Task<List<Guid>> Ids(IChangeSetStore store, ChangeSetPageQuery q) => (await store.ListPageAsync(q, default)).Select(c => c.Id).ToList();

    public static async Task Keeps_the_contract(IChangeSetStore store)
    {
        var a = Change(T, ChangeSetStatus.Pending, "orders.hold", Sam, InitiatorKind.Agent, ["1", "2"]);
        var b = Change(T.AddHours(1), ChangeSetStatus.Applied, "orders.hold", Jordan, InitiatorKind.Human, ["2"]);
        var c = Change(T.AddHours(2), ChangeSetStatus.Applied, "orders.hold", Jordan, InitiatorKind.Human, ["3"]);
        var d = Change(T.AddHours(3), ChangeSetStatus.Rejected, "orders.hold", Sam, InitiatorKind.Agent, ["4"], new Approval("priya", Decision.Reject, T.AddHours(4), "Too early"));
        foreach (var cs in new[] { a, b, c, d }) await Put(store, cs);

        // The window: from is inclusive, to is exclusive, to the tick; newest first like every page.
        Assert.Equal([c.Id, b.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, FromUtc: T.AddHours(1), ToUtc: T.AddHours(3))));
        Assert.Equal([b.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, FromUtc: T.AddHours(1), ToUtc: T.AddHours(2))));
        Assert.Equal([d.Id, c.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, FromUtc: T.AddHours(2))));
        Assert.Equal([a.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, ToUtc: T.AddHours(1))));
        Assert.Empty(await Ids(store, new ChangeSetPageQuery(Any, 10, FromUtc: T.AddHours(1), ToUtc: T.AddHours(1))));

        // Any of some records, found through the record index; one change once, even when it touches two of them.
        var one = new[] { new RecordRef("Order", "2"), new RecordRef("Order", "3") };
        Assert.Equal([c.Id, b.Id, a.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AnyRecord: one)));
        Assert.Equal([a.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AnyRecord: [new RecordRef("Order", "1"), new RecordRef("Order", "1")])));
        Assert.Empty(await Ids(store, new ChangeSetPageQuery(Any, 10, AnyRecord: [new RecordRef("Order", "9"), new RecordRef("Refund", "2")])));
        Assert.Empty(await Ids(store, new ChangeSetPageQuery(Any, 10, AnyRecord: [])));
        Assert.Equal([a.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AnyRecord: [new RecordRef("Refund", "2"), new RecordRef("Order", "1")]))); // two entities, one of them matching

        // Together with the other filters, and by keyset.
        Assert.Equal([b.Id, a.Id], await Ids(store, new ChangeSetPageQuery([ChangeSetStatus.Applied, ChangeSetStatus.Pending], 10, AnyRecord: one, ToUtc: T.AddHours(2))));
        Assert.Equal([b.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AnyRecord: one, FromUtc: T.AddMinutes(30), ToUtc: T.AddHours(2))));
        Assert.Equal([a.Id], await Ids(store, new ChangeSetPageQuery(Any, 1, ChangeSetCursor.Of(b), AnyRecord: one)));
        Assert.Equal([c.Id], await Ids(store, new ChangeSetPageQuery(Any, 1, AnyRecord: one)));
        Assert.Equal([a.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AuthorSubject: Sam, AnyRecord: one)));

        // The lists have a limit a provider can keep.
        var many = Enumerable.Range(0, ChangeSetPageQuery.MaxAnyRecord + 1).Select(i => new RecordRef("Other", i.ToString())).ToList();
        await Assert.ThrowsAsync<ArgumentException>(() => store.ListPageAsync(new ChangeSetPageQuery(Any, 10, AnyRecord: many), default));
        Assert.Equal([a.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AnyRecord: many.Take(ChangeSetPageQuery.MaxAnyRecord - 1).Append(new RecordRef("Order", "1")).ToList())));

        // The columns: the filters by action and by agent, an agent's own suggestions only, and the same counts as paging reads.
        var pricing = Change(T.AddHours(6), ChangeSetStatus.Applied, "prices.cut", Principal.Human("nora").Via(Principal.Agent("agent:pricing")), InitiatorKind.Agent, ["5"]);
        await Put(store, pricing);
        Assert.Equal([pricing.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, ActionName: "prices.cut")));
        Assert.Equal([pricing.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AgentId: "agent:pricing")));
        Assert.Equal([pricing.Id, d.Id, a.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AgentsOnly: true))); // not the two of Jordan's own
        Assert.Equal([a.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AgentId: "agent:assistant", ActionName: "orders.hold", ToUtc: T.AddHours(1))));
        var window = new SuggestionCountQuery(T.AddDays(-1), T.AddDays(1));
        var counted = await store.CountSuggestionsAsync(window, default);
        var paged = await SuggestionCounts.FromPagesAsync(store, window, default);
        Assert.Equal(paged.OrderBy(c => c.ToString()), counted.OrderBy(c => c.ToString()));
        Assert.Equal([("agent:assistant", "orders.hold", ChangeSetStatus.Pending, 1), ("agent:assistant", "orders.hold", ChangeSetStatus.Rejected, 1), ("agent:pricing", "prices.cut", ChangeSetStatus.Applied, 1)],
            counted.OrderBy(c => c.AgentId).ThenBy(c => c.Status).Select(c => (c.AgentId, c.ActionName, c.Status, c.Count)));
        Assert.Equal([("agent:pricing", "prices.cut")], (await store.CountSuggestionsAsync(window with { ActionName = "prices.cut" }, default)).Select(c => (c.AgentId, c.ActionName)));
        Assert.Equal(["agent:assistant", "agent:assistant"], (await store.CountSuggestionsAsync(window with { AgentId = "agent:assistant" }, default)).Select(c => c.AgentId));
        Assert.Empty(await store.CountSuggestionsAsync(new SuggestionCountQuery(T.AddHours(6) + TimeSpan.FromTicks(1), T.AddDays(1)), default)); // the window, to the tick
        Assert.Single(await store.CountSuggestionsAsync(new SuggestionCountQuery(T.AddHours(6), T.AddHours(6) + TimeSpan.FromTicks(1)), default));
        // Written at insert and the same after the change moves on (the columns are never changed).
        Assert.True(await store.TryUpdateAsync(a with { Version = 2, Status = ChangeSetStatus.Withdrawn }, 1, new AuditDraft(a.Id, "Withdrawn", "sam", T.AddHours(7), "{}"), [], default));
        Assert.Equal([a.Id], await Ids(store, new ChangeSetPageQuery(Any, 10, AgentId: "agent:assistant", ActionName: "orders.hold", ToUtc: T.AddHours(1))));

        // The review record on top of it: the redo found through the index, the reason as the person said it.
        var row = Assert.Single(await ReviewRecord.ReadAsync(store, new ReviewRecordQuery(T.AddDays(-1), T.AddDays(1), "agent:assistant"), default));
        Assert.Equal(("agent:assistant", "orders.hold", 2, 0, 1, 0, 2), (row.Agent, row.Action, row.Suggested, row.Waiting, row.Rejected, row.Redone, row.Decided));
        var again = Change(T.AddHours(5), ChangeSetStatus.Applied, "orders.hold", Jordan, InitiatorKind.Human, ["4", "7"]);
        await Put(store, again);
        row = Assert.Single(await ReviewRecord.ReadAsync(store, new ReviewRecordQuery(T.AddDays(-1), T.AddDays(1), "agent:assistant"), default));
        Assert.Equal(1, row.Redone);
        Assert.Equal(["Too early"], row.Rejections.Select(r => r.Reason));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_store_reads_a_window_and_any_of_some_records(Provider p)
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        s.AddDbContext<CleanDb>(o => use(o));
        s.AddVetoable<CleanDb>();
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<CleanDb>().Database.EnsureCreated();
        await Keeps_the_contract(sp.GetRequiredService<IChangeSetStore>());
    }

    [Fact]
    public Task The_in_memory_store_reads_the_same_way() => Keeps_the_contract(new InMemoryChangeSetStore());
}
