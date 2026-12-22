using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0002: deterministic replay and a complete diff. Each test reproduces a retro finding.</summary>
public class ReplayTests
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private static async Task<ChangeSet> ProposeAndApprove(Shop shop, string action, object args)
    {
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call(action, args), Jordan, InitiatorKind.Human);
        return await shop.Vetoable.ApproveAsync(cs.Id, Priya);
    }

    [Fact]
    public async Task Parent_and_children_with_generated_Guid_keys_apply_B12()
    {
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("shipments.create", new { orderId = 1048, skus = new[] { "A", "B" } }), Jordan, InitiatorKind.Human);

        var lines = cs.Diff.Changes.Where(c => c.Entity == "ShipmentLine").ToList();
        Assert.All(lines, l => Assert.Contains(l.Fields, f => f is { Field: "ShipmentId", After: "+1" })); // FK names the new parent

        var applied = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        var shipment = shop.Query(db => db.Shipments.Include(s => s.Lines).Single());
        Assert.Equal(2, shipment.Lines.Count);

        // What actually happened, with real keys (for undo and events).
        Assert.Contains(applied.AppliedDiff!.Changes, c => c.Entity == "Shipment" && c.Key == shipment.Id.ToString());
        Assert.All(applied.AppliedDiff.Changes.Where(c => c.Entity == "ShipmentLine"),
            l => Assert.Contains(l.Fields, f => f.Field == "ShipmentId" && f.After == shipment.Id.ToString()));
    }

    [Fact]
    public async Task Time_from_IVetoableValues_is_what_approvers_saw_and_what_is_written_B13()
    {
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("shipments.create", new { orderId = 1048, skus = new[] { "A" } }), Jordan, InitiatorKind.Human);
        var shown = cs.Diff.Changes.Single(c => c.Entity == "Shipment").Fields.Single(f => f.Field == "CreatedAt").After;

        await Task.Delay(20);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        Assert.Equal(shown, DiffCapture.Format(shop.Query(db => db.Shipments.Single().CreatedAt)));
    }

    [Fact]
    public async Task Wall_clock_in_an_action_goes_stale_and_writes_nothing()
    {
        await using var shop = new Shop();
        var result = await ProposeAndApprove(shop, "shipments.create_wall_clock", new { orderId = 1048 });
        Assert.Equal(ChangeSetStatus.Stale, result.Status);
        Assert.Equal(0, shop.Query(db => db.Shipments.Count()));
    }

    [Fact]
    public async Task Natural_key_of_a_new_row_is_shown_and_fingerprinted_B15()
    {
        await using var shop = new Shop();
        var bob = await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "bob", role = "admin" }), Jordan, InitiatorKind.Human);
        var eve = await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "eve", role = "viewer" }), Jordan, InitiatorKind.Human);

        Assert.Equal("bob,admin", bob.Diff.Changes.Single().Key);
        Assert.NotEqual(bob.Fingerprint, eve.Fingerprint);
        var applied = await shop.Vetoable.ApproveAsync(bob.Id, Priya);
        Assert.True(applied.Status == ChangeSetStatus.Applied, applied.StatusReason);
    }

    [Fact]
    public async Task Bytes_and_primitive_collections_are_visible_B14()
    {
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("attachments.add", new { id = 7, base64 = "AQID", tags = new[] { "x", "y" } }), Jordan, InitiatorKind.Human);
        var fields = cs.Diff.Changes.Single().Fields;
        Assert.Contains(fields, f => f.Field == "Data" && f.After!.StartsWith("sha256:") && f.After.EndsWith("(3 bytes)"));
        Assert.Contains(fields, f => f is { Field: "Tags", After: """["x","y"]""" });
        Assert.Contains(fields, f => f is { Field: "Id", After: "7" }); // not generated: a normal field
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);

        var replace = await shop.Vetoable.ProposeAsync(shop.Actions.Call("attachments.replace", new { id = 7, base64 = "BAUG" }), Jordan, InitiatorKind.Human);
        Assert.Contains(replace.Diff.Changes.Single().Fields, f => f.Field == "Data" && f.Before != f.After); // a blob-only change is a change
    }

    [Fact]
    public async Task Bulk_delete_is_refused_at_propose_and_nothing_happens_B16()
    {
        await using var shop = new Shop();
        shop.Query(db => { db.Attachments.Add(new Attachment { Id = 1, Data = [1] }); return db.SaveChanges(); });

        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("attachments.purge", new { }), Jordan, InitiatorKind.Human));
        Assert.Contains("ExecuteDelete", ex.Message);
        Assert.Equal(1, shop.Query(db => db.Attachments.Count()));
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));
    }

    [Fact]
    public async Task Raw_sql_is_refused_B16()
    {
        await using var shop = new Shop();
        await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.raw_sql", new { }), Jordan, InitiatorKind.Human));
        Assert.All(shop.Query(db => db.Orders.ToList()), o => Assert.NotEqual("X", o.Status));
    }

    [Fact]
    public async Task Delete_that_would_cascade_unseen_is_refused_and_loaded_cascade_is_shown_B16()
    {
        await using var shop = new Shop();
        shop.Query(db => { db.Refunds.Add(new Refund { OrderId = 1049, Amount = 5m, Reason = "r" }); return db.SaveChanges(); });

        await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.delete", new { orderId = 1049, loadRefunds = false }), Jordan, InitiatorKind.Human));

        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.delete", new { orderId = 1049, loadRefunds = true }), Jordan, InitiatorKind.Human);
        Assert.Contains(cs.Diff.Changes, c => c is { Entity: "Refund", Kind: ChangeKind.Deleted });
    }

    [Fact]
    public async Task Effect_payload_reaches_the_outbox_B20()
    {
        await using var shop = new Shop();
        var applied = await ProposeAndApprove(shop, "shipments.create", new { orderId = 1048, skus = new[] { "A" } });
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        Assert.Contains("customer-1048@example.test", shop.Query(db => db.Set<OutboxRow>().Single(o => o.Kind != OutboxRow.EventKind).PayloadJson));
    }

    [Fact]
    public async Task Enums_are_stored_as_names_B33()
    {
        await using var shop = new Shop();
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "bob", role = "admin" }), Jordan, InitiatorKind.Human);
        var json = shop.Query(db => db.Set<ChangeSetRow>().Single().Json);
        Assert.Contains("\"Pending\"", json);
        Assert.Contains("\"Ordinary\"", json);
    }

    [Fact]
    public async Task Row_created_and_deleted_in_one_run_is_not_in_the_diff_B24()
    {
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("shipments.draft_and_cancel", new { orderId = 1048 }), Jordan, InitiatorKind.Human);
        Assert.DoesNotContain(cs.Diff.Changes, c => c.Entity == "Shipment");
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
    }
}
