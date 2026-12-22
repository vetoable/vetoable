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
}
