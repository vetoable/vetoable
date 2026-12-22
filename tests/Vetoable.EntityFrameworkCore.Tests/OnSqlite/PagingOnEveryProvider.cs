// The SQLite cases of tests/Vetoable.Matrix.Tests/PagingOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>ADR 0015 §6: the store pages ChangeSets by keyset, the same on SQLite, PostgreSQL, SQL Server and in memory.</summary>
[Collection("sqlite-db")]
public class PagingOnEveryProvider(Databases dbs)
{
    private static readonly DateTimeOffset T = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya"), Bot = Principal.Agent("agent:refunds");
    private static readonly ChangeSetStatus[] Open = [ChangeSetStatus.Pending, ChangeSetStatus.Approved, ChangeSetStatus.Applied];

    private static ChangeSet Change(DateTimeOffset at, Principal author, ChangeSetStatus status = ChangeSetStatus.Pending) => new()
    {
        Id = Guid.NewGuid(), Version = 1, Status = status, Author = author, Initiator = InitiatorKind.Human,
        Action = new ActionCall("refunds.issue", "sig", "{}"), Diff = Diff.Empty, Fingerprint = "f", RequiredApprovals = 1,
        CreatedAtUtc = at, ExpiresAtUtc = at.AddDays(7),
    };

    private static Task Insert(IChangeSetStore store, ChangeSet cs) =>
        store.InsertAsync(cs, new AuditDraft(cs.Id, "Proposed", cs.Author.AuditId, cs.CreatedAtUtc, "{}"), [], default);

    /// <summary>Ties on the time (three at T, the same tick), an agent acting for Jordan, one alone, closed and open statuses.</summary>
    private static async Task<List<ChangeSet>> Seed(IChangeSetStore store)
    {
        var all = new List<ChangeSet>
        {
            Change(T, Jordan), Change(T, Priya), Change(T, Jordan.Via(Bot)), Change(T.AddTicks(1), Bot),
            Change(T.AddSeconds(1), Jordan, ChangeSetStatus.Applied), Change(T.AddSeconds(1), Priya, ChangeSetStatus.Rejected),
            Change(T.AddSeconds(2), Jordan), Change(T.AddSeconds(2), Priya, ChangeSetStatus.Approved), Change(T.AddSeconds(3), Jordan.Via(Bot)),
        };
        foreach (var cs in all) await Insert(store, cs);
        return all;
    }

    private static async Task<List<ChangeSet>> All(IChangeSetStore store, ChangeSetPageQuery q, Func<Task>? afterFirstPage = null)
    {
        var seen = new List<ChangeSet>();
        ChangeSetCursor? after = null;
        for (var pages = 0; pages < 100; pages++)
        {
            var page = await store.ListPageAsync(q with { After = after }, default);
            Assert.True(page.Count <= q.Limit);
            seen.AddRange(page);
            if (pages == 0 && afterFirstPage is not null) await afterFirstPage();
            if (page.Count < q.Limit) return seen;
            after = ChangeSetCursor.Of(page[^1]);
        }
        throw new InvalidOperationException("Paging never ended.");
    }

    public static async Task Keeps_the_contract(IChangeSetStore store)
    {
        var all = await Seed(store);
        var open = all.Where(c => Open.Contains(c.Status)).ToList();
        var whole = await store.ListPageAsync(new ChangeSetPageQuery(Open, 1000), default);
        Assert.Equal(open.Select(c => c.Id).Order(), whole.Select(c => c.Id).Order()); // the status filter
        Assert.Equal(whole.Select(c => c.CreatedAtUtc), whole.Select(c => c.CreatedAtUtc).OrderDescending()); // newest first

        foreach (var limit in new[] { 1, 2, 3, 7 })
        {
            var paged = await All(store, new ChangeSetPageQuery(Open, limit));
            Assert.Equal(whole.Select(c => c.Id), paged.Select(c => c.Id)); // the same order, no repeat, no gap - ties included
        }

        // Proposed while someone pages: newer than any cursor, so the pages neither repeat nor skip anything.
        var during = await All(store, new ChangeSetPageQuery(Open, 2), () => Insert(store, Change(T.AddSeconds(10), Priya)));
        Assert.Equal(whole.Select(c => c.Id), during.Select(c => c.Id));

        // "Mine": the author's subject, an agent acting for them included; an agent alone is its own subject.
        var jordans = await All(store, new ChangeSetPageQuery(Open, 2, AuthorSubject: Jordan));
        Assert.Equal(open.Where(c => c.Author.Subject.Id == "jordan").Select(c => c.Id).Order(), jordans.Select(c => c.Id).Order());
        Assert.Equal(5, jordans.Count); // two of them through the agent
        var fromVia = await store.ListPageAsync(new ChangeSetPageQuery(Open, 10, AuthorSubject: Jordan.Via(Bot)), default);
        Assert.Equal(jordans.Select(c => c.Id).Order(), fromVia.Select(c => c.Id).Order()); // the subject counts, not the actor
        var bots = await store.ListPageAsync(new ChangeSetPageQuery(Open, 10, AuthorSubject: Bot), default);
        Assert.Equal(all[3].Id, Assert.Single(bots).Id);
        Assert.Empty(await store.ListPageAsync(new ChangeSetPageQuery(Open, 10, AuthorSubject: Principal.Agent("jordan")), default)); // kind counts
    }

    /// <summary>
    /// ADR 0015 §6 written limit (review B-2): a change committed late with a CreatedAt behind a reader's cursor (another
    /// instance's clock, a slow commit) is not on that reader's later pages; a fresh read from the first page has it, once.
    /// </summary>
    public static async Task Keeps_the_late_commit_guarantee(IChangeSetStore store)
    {
        var at = T.AddDays(1);
        foreach (var s in new[] { 4, 3, 2, 1 }) await Insert(store, Change(at.AddSeconds(s), Jordan));
        var q = new ChangeSetPageQuery([ChangeSetStatus.Pending], 2);
        var first = await store.ListPageAsync(q with { Statuses = [ChangeSetStatus.Pending], After = new ChangeSetCursor(at.AddSeconds(5), Guid.Empty) }, default);
        Assert.Equal([at.AddSeconds(4), at.AddSeconds(3)], first.Select(c => c.CreatedAtUtc));
        var behind = Change(at.AddSeconds(3.5), Priya); // committed now, stamped earlier: behind the cursor
        var ahead = Change(at.AddSeconds(1.5), Priya);  // committed now, still ahead of the cursor
        await Insert(store, behind);
        await Insert(store, ahead);
        var rest = await store.ListPageAsync(q with { After = ChangeSetCursor.Of(first[^1]), Limit = 10 }, default);
        Assert.DoesNotContain(behind.Id, rest.Select(c => c.Id)); // the stated limit
        Assert.Contains(ahead.Id, rest.Select(c => c.Id));
        var fresh = await store.ListPageAsync(q with { After = new ChangeSetCursor(at.AddSeconds(5), Guid.Empty), Limit = 10 }, default);
        Assert.Single(fresh, c => c.Id == behind.Id); // a fresh read has every committed change, once
        Assert.Equal(6, fresh.Count(c => c.CreatedAtUtc >= at)); // the store may hold older ones of another test part
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Pages_by_keyset_with_ties_inserts_and_authors(Provider p)
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        s.AddDbContext<CleanDb>(o => use(o));
        s.AddVetoable<CleanDb>();
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<CleanDb>().Database.EnsureCreated();
        await Keeps_the_contract(sp.GetRequiredService<IChangeSetStore>());
        await Keeps_the_late_commit_guarantee(sp.GetRequiredService<IChangeSetStore>());
    }

    [Fact]
    public async Task The_in_memory_store_pages_the_same_way()
    {
        await Keeps_the_contract(new InMemoryChangeSetStore());
        await Keeps_the_late_commit_guarantee(new InMemoryChangeSetStore());
    }
}
