using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0009 §2-§3: the built-in revert reads the applied change it takes back from the app's own database and refuses, with
/// the reason, a change that is not there, not applied, or names what it cannot write back.
/// </summary>
public class RevertRefusalsTests
{
    private static async Task<Guid> Stored(Shop shop, ChangeSetStatus status, Diff? applied, params EntityChange[] proposed)
    {
        var now = DateTimeOffset.UtcNow;
        var cs = new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = status, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("orders.hold", "s", "{}"), Diff = new Diff(proposed, []), Fingerprint = "f", RequiredApprovals = 1,
            CreatedAtUtc = now, ExpiresAtUtc = now.AddDays(1), AppliedDiff = applied,
        };
        var audit = new AuditDraft(cs.Id, "Proposed", "jordan", now, "{}");
        await shop.Services.GetRequiredService<IChangeSetStore>().InsertAsync(cs, audit, [ChangeSetEvent.For(cs, audit)], default);
        return cs.Id;
    }

    private static async Task<string> Refusal(Shop shop, Guid id)
    {
        await using var scope = shop.Services.CreateAsyncScope();
        var revert = scope.ServiceProvider.GetRequiredService<RevertActions<ShopDb>>();
        return (await Assert.ThrowsAnyAsync<VetoableException>(() => revert.Revert(id, default))).Message;
    }

    private static Diff Applied(params EntityChange[] rows) => new(rows, []);

    [Fact]
    public async Task A_change_that_is_not_there_or_not_applied_is_not_taken_back()
    {
        await using var shop = new Shop();
        var missing = Guid.NewGuid();
        Assert.Equal($"Change {missing} was not found.", await Refusal(shop, missing));
        var pending = await Stored(shop, ChangeSetStatus.Pending, null);
        Assert.Equal($"Change {pending} is Pending, not applied.", await Refusal(shop, pending));
        var noDiff = await Stored(shop, ChangeSetStatus.Applied, null);
        Assert.Equal($"Change {noDiff} has no applied diff.", await Refusal(shop, noDiff));
    }

    [Fact]
    public async Task Rows_it_cannot_write_back_are_left_to_people_and_nothing_is_written()
    {
        await using var shop = new Shop();
        async Task<string> Of(params EntityChange[] rows) => await Refusal(shop, await Stored(shop, ChangeSetStatus.Applied, Applied(rows)));
        Assert.Equal("Nope cannot be taken back automatically.", await Of(new EntityChange("Nope", "1", ChangeKind.Modified, [new("A", "1", "2")])));
        Assert.Equal("Order 1048 has a value Vetoable does not show; take it back by hand (ADR 0009 §3).",
            await Of(new EntityChange("Order", "1048", ChangeKind.Modified, [new("Address.Street", "a", "b")])));
        Assert.Equal("Order 4242 no longer exists; take it back by hand.", await Of(new EntityChange("Order", "4242", ChangeKind.Modified, [new("Status", "a", "b")])));
        Assert.Equal("Order 1048.Status was changed since; take it back by hand.",
            await Of(new EntityChange("Order", "1048", ChangeKind.Modified, [new("Status", "Held", "Lost")])));
        // Newest row first: the order's refusal comes before the refund is looked at.
        Assert.Equal("Order 1048.Region was changed since; take it back by hand.", await Of(
            new EntityChange("Refund", "77", ChangeKind.Added, []), new EntityChange("Order", "1048", ChangeKind.Modified, [new("Region", "QC", "BC")])));
        Assert.Equal(("Delivered", "ON"), shop.Query(db => (db.Orders.Single(o => o.Id == 1048).Status, db.Orders.Single(o => o.Id == 1048).Region)));
    }

    [Fact]
    public async Task A_field_that_still_holds_what_the_change_wrote_goes_back()
    {
        await using var shop = new Shop();
        var id = await Stored(shop, ChangeSetStatus.Applied, Applied(new EntityChange("Order", "1048", ChangeKind.Modified, [new("Status", "Held", "Delivered"), new("Paid", "5", "20")])));
        await using (var scope = shop.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<RevertActions<ShopDb>>().Revert(id, default);
        Assert.Equal(("Held", 5m), shop.Query(db => (db.Orders.Single(o => o.Id == 1048).Status, db.Orders.Single(o => o.Id == 1048).Paid)));
    }

    [Fact]
    public async Task A_deleted_row_is_not_put_back_when_its_key_or_its_parts_cannot_be_written_as_they_were()
    {
        await using var shop = new Shop();
        async Task<string> Of(params EntityChange[] rows) => await Refusal(shop, await Stored(shop, ChangeSetStatus.Applied, Applied(rows)));
        // Refund's key is made by the database: a new row would get another one.
        Assert.Equal("Refund 5 had a database-generated key; re-inserting it is not supported (ADR 0009 §3).", await Of(new EntityChange("Refund", "5", ChangeKind.Deleted, [])));
        // A row recorded under an owned type's own name, as changes were before owned rows were shown on their owner.
        Assert.Equal("ParcelContact 9 is owned by another entity; take it back by hand (ADR 0009 §3).", await Of(new EntityChange("ParcelContact", "9", ChangeKind.Modified, [])));
        Assert.Equal(0, shop.Query(db => db.Refunds.Count()));
    }

    [Fact]
    public async Task A_row_with_a_key_of_two_parts_is_looked_up_by_both()
    {
        await using var shop = new Shop();
        shop.Query(db => { db.UserRoles.Add(new UserRole { UserId = "sam", Role = "admin" }); return db.SaveChanges(); });
        // A deleted row holds every column it had; a created one is found by its key.
        async Task<Guid> Change(ChangeKind kind, string key) => await Stored(shop, ChangeSetStatus.Applied, Applied(new EntityChange("UserRole", key, kind,
            kind == ChangeKind.Deleted ? [new("UserId", key.Split(',')[0], null), new("Role", key.Split(',')[1], null)] : [])));
        // Another role of the same person, and the same role of another person, are other rows.
        Assert.Equal("UserRole sam,viewer no longer exists; take it back by hand.", await Refusal(shop, await Change(ChangeKind.Added, "sam,viewer")));
        Assert.Equal("UserRole nora,admin no longer exists; take it back by hand.", await Refusal(shop, await Change(ChangeKind.Added, "nora,admin")));
        Assert.Equal("UserRole sam,admin exists again; take it back by hand.", await Refusal(shop, await Change(ChangeKind.Deleted, "sam,admin")));
        // A deleted role comes back beside the one that is there; a granted one is taken away and the other stays.
        await using (var scope = shop.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<RevertActions<ShopDb>>().Revert(await Change(ChangeKind.Deleted, "sam,viewer"), default);
        await using (var scope = shop.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<RevertActions<ShopDb>>().Revert(await Change(ChangeKind.Deleted, "nora,admin"), default);
        Assert.Equal(["nora/admin", "sam/admin", "sam/viewer"], shop.Query(db => db.UserRoles.Select(r => r.UserId + "/" + r.Role).ToList()).Order());
        await using (var scope = shop.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<RevertActions<ShopDb>>().Revert(await Change(ChangeKind.Added, "sam,admin"), default);
        Assert.Equal(["nora/admin", "sam/viewer"], shop.Query(db => db.UserRoles.Select(r => r.UserId + "/" + r.Role).ToList()).Order());
    }
}
