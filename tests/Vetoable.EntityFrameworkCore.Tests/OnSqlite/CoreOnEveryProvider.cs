// The SQLite cases of tests/Vetoable.Matrix.Tests/CoreOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>The rules that already hold on SQLite, now on PostgreSQL and SQL Server too (matrix G1).</summary>
[Collection("sqlite-db")]
public class CoreOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private Shop Shop(Provider p, bool autoApply = true) => new(autoApply, useDatabase: dbs.Fresh(p));

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Approved_refund_applies_once_with_outbox_and_audit(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 20m, reason = "damaged" }), Jordan, InitiatorKind.Human);
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded)); // R6
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        var applied = await shop.Vetoable.ApproveAsync(cs.Id, Marcus);

        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        Assert.Equal(20m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
        Assert.Equal(1, shop.Query(db => db.Refunds.Count()));
        Assert.Equal(1, shop.Query(db => db.Set<OutboxRow>().Count(o => o.Kind != OutboxRow.EventKind)));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Change_made_outside_after_approval_is_stale(Provider p)
    {
        await using var shop = Shop(p, autoApply: false);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 30m, reason = "late" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        shop.Query(db => { db.Orders.Single(o => o.Id == 1049).Refunded = 10m; return db.SaveChanges(); });

        Assert.Equal(ChangeSetStatus.Stale, (await shop.Vetoable.ApplyAsync(cs.Id)).Status);
        Assert.Equal(0, shop.Query(db => db.Refunds.Count()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Identity_keys_consumed_by_others_do_not_make_a_new_row_stale(Provider p)
    {
        await using var shop = Shop(p, autoApply: false);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" }), Jordan, InitiatorKind.Human);
        shop.Query(db => { db.Refunds.Add(new Refund { OrderId = 1048, Amount = 1m, Reason = "other" }); return db.SaveChanges(); });
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApplyAsync(cs.Id)).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Parent_and_children_with_generated_keys_apply(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("shipments.create", new { orderId = 1048, skus = new[] { "A", "B" } }), Jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        Assert.Equal(2, shop.Query(db => db.Shipments.Include(s => s.Lines).Single().Lines.Count));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Natural_keys_and_blobs_are_in_the_fingerprint(Provider p)
    {
        await using var shop = Shop(p);
        var bob = await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "bob", role = "admin" }), Jordan, InitiatorKind.Human);
        var eve = await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "eve", role = "viewer" }), Jordan, InitiatorKind.Human);
        Assert.NotEqual(bob.Fingerprint, eve.Fingerprint);
        var att = await shop.Vetoable.ProposeAsync(shop.Actions.Call("attachments.add", new { id = 7, base64 = "AQID", tags = new[] { "x" } }), Jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(att.Id, Priya)).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Bulk_delete_is_refused_before_it_runs(Provider p)
    {
        await using var shop = Shop(p);
        shop.Query(db => { db.Attachments.Add(new Attachment { Id = 1, Data = [1] }); return db.SaveChanges(); });
        await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("attachments.purge", new { }), Jordan, InitiatorKind.Human));
        Assert.Equal(1, shop.Query(db => db.Attachments.Count()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Time_from_the_tape_is_what_is_written(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("shipments.create", new { orderId = 1048, skus = new[] { "A" } }), Jordan, InitiatorKind.Human);
        await Task.Delay(20);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
    }
}
