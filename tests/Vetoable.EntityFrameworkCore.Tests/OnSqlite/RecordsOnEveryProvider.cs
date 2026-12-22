// The SQLite cases of tests/Vetoable.Matrix.Tests/RecordsOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>ADR 0016 §1: the record index is written with the change, the same on SQLite, PostgreSQL, SQL Server and in memory.</summary>
[Collection("sqlite-db")]
public class RecordsOnEveryProvider(Databases dbs)
{
    private static readonly DateTimeOffset T = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus");
    private static readonly ChangeSetStatus[] Any = Enum.GetValues<ChangeSetStatus>();

    private static EntityChange Row(string entity, string key, ChangeKind kind = ChangeKind.Modified) => new(entity, key, kind, [new FieldChange("X", "1", "2")]);

    private static ChangeSet Change(DateTimeOffset at, params EntityChange[] rows) => new()
    {
        Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Jordan, Initiator = InitiatorKind.Human,
        Action = new ActionCall("refunds.issue", "sig", "{}"), Diff = new Diff(rows, []), Fingerprint = "f", RequiredApprovals = 1,
        CreatedAtUtc = at, ExpiresAtUtc = at.AddDays(7),
    };

    private static AuditDraft Audit(ChangeSet cs, string e) => new(cs.Id, e, "jordan", cs.CreatedAtUtc, "{}");

    private static async Task<List<Guid>> Of(IChangeSetStore store, string entity, string key) =>
        (await store.ListPageAsync(new ChangeSetPageQuery(Any, 100, Record: new RecordRef(entity, key)), default)).Select(c => c.Id).ToList();

    public static async Task Keeps_the_contract(IChangeSetStore store)
    {
        var refund = Change(T, Row("Order", "1048"), Row("Refund", "+1", ChangeKind.Added));
        var hold = Change(T.AddSeconds(1), Row("Order", "1048"), Row("Order", "1049"));
        var roles = Change(T.AddSeconds(2), Row("UserRole", "bob,admin", ChangeKind.Added));
        var tooLong = Change(T.AddSeconds(3), Row("Order", new string('9', RecordRef.MaxKeyLength + 1)));
        foreach (var cs in new[] { refund, hold, roles, tooLong }) await store.InsertAsync(cs, Audit(cs, "Proposed"), [], default);

        Assert.Equal([hold.Id, refund.Id], await Of(store, "Order", "1048")); // newest first, like every page
        Assert.Equal([hold.Id], await Of(store, "Order", "1049"));
        Assert.Equal([roles.Id], await Of(store, "UserRole", "bob,admin")); // a composite key, as diffs show it
        Assert.Empty(await Of(store, "Refund", "+1")); // a placeholder is not a record
        Assert.Empty(await Of(store, "Order", "10")); // exact keys, no prefix match
        // The other filters still hold next to it.
        Assert.Equal([hold.Id], (await store.ListPageAsync(new ChangeSetPageQuery(Any, 1, Record: new RecordRef("Order", "1048")), default)).Select(c => c.Id));
        Assert.Equal([refund.Id], (await store.ListPageAsync(new ChangeSetPageQuery(Any, 1, ChangeSetCursor.Of(hold), Record: new RecordRef("Order", "1048")), default)).Select(c => c.Id));

        // Applied: the diff of the apply brings the real key of the new row, in the same write.
        var applied = refund with { Version = 2, Status = ChangeSetStatus.Applied, AppliedDiff = new Diff([Row("Order", "1048"), Row("Refund", "17", ChangeKind.Added)], []) };
        Assert.True(await store.TryUpdateAsync(applied, 1, Audit(refund, "Applied"), [], default));
        Assert.Equal([refund.Id], await Of(store, "Refund", "17"));
        Assert.Equal([hold.Id, refund.Id], await Of(store, "Order", "1048")); // once, not twice
        var reverted = applied with { Version = 3, Status = ChangeSetStatus.Reverted };
        Assert.True(await store.TryUpdateAsync(reverted, 2, Audit(refund, "Reverted"), [], default)); // indexing again adds nothing twice
        Assert.Equal([refund.Id], await Of(store, "Refund", "17"));

        // A write that loses its compare-and-swap writes no record either.
        var lost = hold with { Version = 2, AppliedDiff = new Diff([Row("Order", "2000")], []) };
        Assert.False(await store.TryUpdateAsync(lost, 5, Audit(hold, "Applied"), [], default));
        Assert.Empty(await Of(store, "Order", "2000"));
        // An insert that fails writes no record: the index is in the change's own write.
        var twin = Change(T.AddSeconds(4), Row("Order", "3000")) with { Id = roles.Id };
        await Assert.ThrowsAnyAsync<Exception>(() => store.InsertAsync(twin, Audit(twin, "Proposed"), [], default));
        Assert.Empty(await Of(store, "Order", "3000"));

        // The audit of one change: its whole chain, by Seq, nothing of the others.
        var chain = await store.GetAuditAsync(refund.Id, default);
        Assert.Equal(["Proposed", "Applied", "Reverted"], chain.Select(e => e.Event));
        Assert.Equal(chain.Select(e => e.Seq).Order(), chain.Select(e => e.Seq));
        Assert.Null(AuditChain.FindBreak(chain));
        Assert.Empty(await store.GetAuditAsync(Guid.NewGuid(), default));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_store_indexes_records_with_the_change(Provider p)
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
    public Task The_in_memory_store_indexes_the_same_way() => Keeps_the_contract(new InMemoryChangeSetStore());

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_real_apply_indexes_the_key_the_new_row_got_inside_its_transaction(Provider p)
    {
        await using var shop = new Shop(autoApply: true, useDatabase: dbs.Fresh(p));
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "late" }), Jordan, InitiatorKind.Human);
        Assert.Equal([cs.Id], await Of(store, "Order", "1048"));
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Marcus)).Status);
        var refundId = shop.Query(db => db.Refunds.Single().Id).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal([cs.Id], await Of(store, "Refund", refundId));
        Assert.Equal(2, shop.Query(db => db.Set<ChangeSetRecordRow>().Count()));
    }
}
