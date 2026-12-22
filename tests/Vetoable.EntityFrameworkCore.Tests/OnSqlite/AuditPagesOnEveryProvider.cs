// The SQLite cases of tests/Vetoable.Matrix.Tests/AuditPagesOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>ADR 0016 §4: the audit log in pages with filters, the same on SQLite, PostgreSQL, SQL Server and in memory.</summary>
[Collection("sqlite-db")]
public class AuditPagesOnEveryProvider(Databases dbs)
{
    private static readonly DateTimeOffset T = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static ChangeSet Change(Principal author, DateTimeOffset at, params string[] orders) => Coherent.Change(new()
    {
        Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = author, Initiator = InitiatorKind.Human,
        Action = new ActionCall("refunds.issue", "sig", "{}"), RequiredApprovals = 2, Fingerprint = "", CreatedAtUtc = at, ExpiresAtUtc = at.AddDays(7),
        Diff = new Diff(orders.Select(o => new EntityChange("Order", o, ChangeKind.Modified, [new FieldChange("X", "1", "2")])).ToList(), []),
    });

    private static List<long> Seqs(IEnumerable<AuditEntry> e) => e.Select(x => x.Seq).ToList();

    public static async Task Keeps_the_contract(IChangeSetStore store)
    {
        // Written by hand, but as the service writes them: the verify below compares each suggestion with its chain (ADR 0029).
        var a = Change(Principal.Human("sam").Via(Principal.Agent("agent:assistant")), T, "1048");
        var b = Change(Principal.Human("jordan"), T.AddMinutes(1), "1049");
        await store.InsertAsync(a, Coherent.Proposed(a), [], default);
        await store.InsertAsync(b, Coherent.Proposed(b), [], default);
        var (approved, approval) = Coherent.Decided(a, "priya", Decision.Approve, T.AddMinutes(2));
        var (rejected, rejection) = Coherent.Decided(b, "samuel", Decision.Reject, T.AddMinutes(3), "no");
        Assert.True(await store.TryUpdateAsync(approved, 1, approval, [], default));
        Assert.True(await store.TryUpdateAsync(rejected, 1, rejection, [], default));
        Assert.Equal(0, await new InMemoryChangeSetStore().GetAuditHeadAsync(default));
        var all = (await store.GetAuditAsync(default)).ToList();
        Assert.Equal(4, all.Count);

        Assert.Equal(Seqs(all), Seqs(await store.GetAuditPageAsync(new AuditPageQuery(100), default))); // oldest first
        var first = await store.GetAuditPageAsync(new AuditPageQuery(3), default);
        Assert.Equal(Seqs(all.Take(3)), Seqs(first));
        Assert.Equal(Seqs(all.Skip(3)), Seqs(await store.GetAuditPageAsync(new AuditPageQuery(3, first[^1].Seq), default)));
        Assert.Equal([a.Id, a.Id], (await store.GetAuditPageAsync(new AuditPageQuery(10, ChangeSetId: a.Id), default)).Select(e => e.ChangeSetId));
        Assert.Equal([b.Id, b.Id], (await store.GetAuditPageAsync(new AuditPageQuery(10, Record: new RecordRef("Order", "1049")), default)).Select(e => e.ChangeSetId));
        // A person: their own acts and an agent's for them - "sam" is not "samuel".
        Assert.Equal(["sam via agent:assistant"], (await store.GetAuditPageAsync(new AuditPageQuery(10, ActorId: "sam"), default)).Select(e => e.ActorId));
        Assert.Equal(["priya"], (await store.GetAuditPageAsync(new AuditPageQuery(10, ActorId: "priya"), default)).Select(e => e.ActorId));
        // Time: from inclusive, to exclusive.
        Assert.Equal(["ApprovalAdded", "Rejected"],
            (await store.GetAuditPageAsync(new AuditPageQuery(10, FromUtc: T.AddMinutes(2)), default)).Select(e => e.Event));
        Assert.Equal(["Proposed", "Proposed"], (await store.GetAuditPageAsync(new AuditPageQuery(10, ToUtc: T.AddMinutes(2)), default)).Select(e => e.Event));
        Assert.Equal(["Rejected"], (await store.GetAuditPageAsync(
            new AuditPageQuery(10, ChangeSetId: b.Id, ActorId: "samuel", FromUtc: T, ToUtc: T.AddHours(1)), default)).Select(e => e.Event));
        var verify = await AuditVerifier.VerifyAllAsync(store, default);
        Assert.True(verify.Intact, string.Join("; ", verify.Problems.Select(p => p.Text)));
        Assert.All(all, e => Assert.Equal(AuditChain.Current, e.HashVersion)); // the store keeps the version it wrote
        // A snapshot: the head is the last seq; a page up to an earlier one stops there.
        Assert.Equal(all[^1].Seq, await store.GetAuditHeadAsync(default));
        Assert.Equal(Seqs(all.Take(2)), Seqs(await store.GetAuditPageAsync(new AuditPageQuery(10, UpToSeq: all[1].Seq), default)));
        Assert.Empty(await AuditVerifier.SettleAsync(store, all[^1].Seq, TimeSpan.Zero, default));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Pages_and_filters_of_the_audit_log(Provider p)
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
    public Task The_in_memory_store_does_the_same() => Keeps_the_contract(new InMemoryChangeSetStore());
}
