using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0016 §2: may this person see this one row, as it is now - the record badge and history ask it.</summary>
public class RowScopeOneRowTests
{
    [Fact]
    public async Task A_row_is_seen_only_inside_the_scope_and_a_missing_or_malformed_one_is_outside_it()
    {
        await using var shop = new Shop(configureVetoable: v => v.AddRowScope<Order>(p => o => o.Region == "ON"));
        var rows = shop.Services.GetRequiredService<IRowScopeCheck>();
        var jordan = Principal.Human("jordan");
        Assert.True(await rows.CanSeeRowAsync(jordan, new RecordRef("Order", "1048"), default));   // ON
        Assert.False(await rows.CanSeeRowAsync(jordan, new RecordRef("Order", "1049"), default));  // QC
        Assert.False(await rows.CanSeeRowAsync(jordan, new RecordRef("Order", "9999"), default));  // not there
        Assert.False(await rows.CanSeeRowAsync(jordan, new RecordRef("Order", "abc"), default));   // not a key of Order
        Assert.True(await rows.CanSeeRowAsync(jordan, new RecordRef("Refund", "1"), default));     // no scope declared on Refund
        Assert.False(await rows.CanSeeRowAsync(jordan, new RecordRef("Nope", "1"), default));      // no such entity: not visible, never "nothing to hide"
    }

    [Fact]
    public async Task An_approver_sees_a_suggestions_changed_rows_only_when_every_one_of_them_is_in_their_scope()
    {
        // Sam sees every order; everyone else only Ontario's.
        await using var shop = new Shop(autoApply: false, configureVetoable: v => v.AddRowScope<Order>(p => o => p.Id == "sam" || o.Region == "ON"));
        var rows = shop.Services.GetRequiredService<IRowScopeCheck>();
        var (sam, priya) = (Principal.Human("sam"), Principal.Human("priya"));
        var quebec = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "check" }), sam, InitiatorKind.Human);
        var ontario = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "check" }), sam, InitiatorKind.Human);
        Assert.True(await rows.CanSeeChangedRowsAsync(sam, quebec, default));
        Assert.False(await rows.CanSeeChangedRowsAsync(priya, quebec, default));
        Assert.True(await rows.CanSeeChangedRowsAsync(priya, ontario, default));

        // A row the suggestion would create is not there yet and is not asked for: the refund's order decides.
        var refund = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "damaged" }), sam, InitiatorKind.Human);
        Assert.Contains(refund.Diff.Changes, c => c.Kind == ChangeKind.Added && c.Entity == "Refund");
        Assert.True(await rows.CanSeeChangedRowsAsync(priya, refund, default));

        // One row outside is enough, wherever it is in the list.
        var both = quebec with { Diff = new Diff([.. ontario.Diff.Changes, .. quebec.Diff.Changes], []) };
        Assert.False(await rows.CanSeeChangedRowsAsync(priya, both, default));
        Assert.True(await rows.CanSeeChangedRowsAsync(sam, both, default));
    }
}
