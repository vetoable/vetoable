using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.Matrix.Tests;

/// <summary>ADR 0017 §1-2: the live stream reads the audit log by Seq, the same on SQLite, PostgreSQL, SQL Server and in memory.</summary>
[Collection("db")]
public class AuditFeedOnEveryProvider(Databases dbs)
{
    private static readonly DateTimeOffset T = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static ChangeSet Change() => new()
    {
        Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
        Action = new ActionCall("refunds.issue", "sig", "{}"), Diff = Diff.Empty, Fingerprint = "f", RequiredApprovals = 1,
        CreatedAtUtc = T, ExpiresAtUtc = T.AddDays(7),
    };

    private static AuditDraft Draft(ChangeSet cs, string evt) => new(cs.Id, evt, "jordan", T, "{}");

    private static async Task<ChangeSet> Move(IChangeSetStore store, ChangeSet cs, string evt, ChangeSetStatus status)
    {
        var next = cs with { Version = cs.Version + 1, Status = status };
        Assert.True(await store.TryUpdateAsync(next, cs.Version, Draft(next, evt), [], default));
        return next;
    }

    public static async Task Keeps_the_contract(IChangeSetStore store)
    {
        Assert.Equal(0, await store.GetAuditHeadAsync(default));
        Assert.Empty(await store.GetAuditAfterAsync(0, 10, default));

        var a = Change();
        var b = Change();
        await store.InsertAsync(a, Draft(a, "Proposed"), [], default);
        await store.InsertAsync(b, Draft(b, "Proposed"), [], default);
        a = await Move(store, a, "Approved", ChangeSetStatus.Approved);
        b = await Move(store, b, "Rejected", ChangeSetStatus.Rejected);
        a = await Move(store, a, "Applied", ChangeSetStatus.Applied);
        Assert.False(await store.TryUpdateAsync(a with { Version = 9 }, 1, Draft(a, "Lost"), [], default)); // a lost CAS writes no entry

        var log = await store.GetAuditAsync(default);
        var all = await store.GetAuditAfterAsync(0, 100, default);
        Assert.Equal(log.Select(e => e.Seq), all.Select(e => e.Seq)); // every committed entry, in Seq order
        Assert.Equal(new[] { a.Id, b.Id, a.Id, b.Id, a.Id }, all.Select(e => e.ChangeSetId));
        Assert.Equal(new[] { "Proposed", "Proposed", "Approved", "Rejected", "Applied" }, all.Select(e => e.Event));
        Assert.Equal(new long[] { 1, 1, 2, 2, 3 }, all.Select(e => e.Version)); // the version each transition made
        Assert.Equal(a.Version, all[^1].Version);
        Assert.Equal(log[^1].Seq, await store.GetAuditHeadAsync(default));
        Assert.All(all, e => Assert.Equal(T, e.AtUtc));

        // Read by cursor in small batches: the same entries, none twice, none skipped.
        var paged = new List<AuditPosition>();
        for (long after = 0; ;)
        {
            var batch = await store.GetAuditAfterAsync(after, 2, default);
            Assert.True(batch.Count <= 2);
            paged.AddRange(batch);
            if (batch.Count < 2) break;
            after = batch[^1].Seq;
        }
        Assert.Equal(all, paged);
        Assert.Equal(all.Skip(3), await store.GetAuditAfterAsync(all[2].Seq, 100, default));
        Assert.Empty(await store.GetAuditAfterAsync(all[^1].Seq, 100, default));
    }

    private static ServiceProvider Host(Action<DbContextOptionsBuilder> use)
    {
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        s.AddDbContext<CleanDb>(o => use(o));
        s.AddVetoable<CleanDb>();
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        scope.ServiceProvider.GetRequiredService<CleanDb>().Database.EnsureCreated();
        return sp;
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Reads_the_log_by_seq_with_the_version_of_each_transition(Provider p)
    {
        await using var sp = Host(dbs.Fresh(p));
        await Keeps_the_contract(sp.GetRequiredService<IChangeSetStore>());
    }

    /// <summary>
    /// Review E3-2: a store must read the log by Seq itself. A default over GetAuditAsync would read the whole log on every
    /// poll; a store without these methods does not compile instead of being slow in production.
    /// </summary>
    [Theory, InlineData(nameof(IChangeSetStore.GetAuditAfterAsync)), InlineData(nameof(IChangeSetStore.GetAuditHeadAsync))]
    public void Every_store_reads_the_log_by_seq_itself_no_whole_log_default(string method) =>
        Assert.True(typeof(IChangeSetStore).GetMethod(method)!.IsAbstract, $"{method} has a default body");

    [Fact]
    public async Task The_in_memory_store_reads_the_same_way() => await Keeps_the_contract(new InMemoryChangeSetStore());

    /// <summary>
    /// ADR 0017 §2: a transaction that took a number and has not committed is not read; a later one is. PostgreSQL shows the
    /// hole; SQL Server (no read-committed snapshot) may make the read wait for the commit instead. Either way, the held entry is
    /// never read before it commits, and after the commit it is read in its place. SQLite writes one transaction at a time.
    /// </summary>
    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task An_uncommitted_entry_is_a_hole_until_it_commits(Provider p)
    {
        var use = dbs.Fresh(p);
        await using var sp = Host(use);
        var store = sp.GetRequiredService<IChangeSetStore>();
        var first = Change();
        await store.InsertAsync(first, Draft(first, "Proposed"), [], default);
        var before = await store.GetAuditHeadAsync(default);

        await using var scope = sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CleanDb>();
        await using var tx = await db.Database.BeginTransactionAsync();
        var held = new AuditRow { ChangeSetId = Guid.NewGuid(), Event = "Proposed", ActorId = "jordan", AtUtc = T, PayloadJson = "{}", PrevHash = AuditChain.Genesis, Hash = "x" };
        db.Set<AuditRow>().Add(held);
        await db.SaveChangesAsync(); // the number is taken, the transaction stays open
        Assert.True(held.Seq > before);

        var later = Change();
        var write = store.InsertAsync(later, Draft(later, "Proposed"), [], default);
        var read = Task.Run(async () =>
        {
            await write;
            return await store.GetAuditAfterAsync(before, 10, default);
        });
        await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(3)));
        var readBeforeCommit = read.IsCompleted;
        if (readBeforeCommit)
        {
            var seen = await read;
            Assert.DoesNotContain(held.Seq, seen.Select(e => e.Seq)); // never read before it commits
            Assert.Equal(later.Id, Assert.Single(seen).ChangeSetId);
            Assert.True(seen[0].Seq > held.Seq); // a hole: the later number committed first
        }
        if (p == Provider.Postgres) Assert.True(readBeforeCommit, "PostgreSQL reads past an uncommitted insert");

        await tx.CommitAsync();
        await write;
        await read;
        var after = await store.GetAuditAfterAsync(before, 10, default);
        Assert.Equal(new[] { held.ChangeSetId, later.Id }, after.Select(e => e.ChangeSetId)); // in its place once committed
        Assert.True(after[0].Seq < after[1].Seq);
    }
}
