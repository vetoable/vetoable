using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// A new row seen through a row scope from the values the change proposes fails closed: a member the scope reads that cannot be given
/// its proposed value leaves the row not visible, never the default of the type (a scope like "TenantId == null || TenantId == t").
/// </summary>
public class ProposedRowScopeTests
{
    private static readonly Principal Priya = Principal.Human("priya");

    private static async Task<bool> Sees(Shop shop, EntityChange change) =>
        await ((EfRowScopeCheck<ShopDb>)shop.Services.GetRequiredService<IRowScopeCheck>()).CanSeeChangeAsync(Priya, change, default);

    private static EntityChange New(string entity, params (string Field, string? After)[] fields) =>
        new(entity, "+1", ChangeKind.Added, fields.Select(f => new FieldChange(f.Field, null, f.After)).ToList());

    private static Shop ShipmentScope() => new(configureVetoable: v => v
        .AddRowScope<Shipment>(_ => s => s.OrderId == 0 || s.OrderId == 7) // "no tenant, or mine"
        .AllRows<Order>().AllRows<Refund>().AllRows<TaxRate>().AllRows<ShipmentLine>().AllRows<UserRole>().AllRows<Attachment>().AllRows<Parcel>().AllRows<Courier>().AllRows<Ledger>().AllRows<Contact>());

    [Fact]
    public async Task A_proposed_value_the_scope_reads_decides()
    {
        await using var shop = ShipmentScope();
        Assert.True(await Sees(shop, New("Shipment", ("OrderId", "7"))));
        Assert.False(await Sees(shop, New("Shipment", ("OrderId", "8"))));
        Assert.True(await Sees(shop, New("Shipment", ("CreatedAt", "2026-12-19T10:00:00.0000000+00:00")))); // the scope does not read it; OrderId is unset
    }

    [Fact]
    public async Task A_value_that_cannot_be_given_is_not_visible_whatever_the_default_would_say()
    {
        await using var shop = ShipmentScope();
        Assert.False(await Sees(shop, New("Shipment", ("OrderId", "(set when applied)")))); // a stamped or volatile value
        Assert.False(await Sees(shop, New("Shipment", ("OrderId", "(set by the database)"))));
        Assert.False(await Sees(shop, new EntityChange("Shipment", "+1", ChangeKind.Added, [new FieldChange("OrderId", null, "+2") { Ref = "Order" }]))); // another new row
    }

    [Fact]
    public async Task A_scope_through_a_parent_does_not_show_a_proposed_row_whose_parent_does_not_exist()
    {
        // A refund is seen through its order, and Priya sees the orders of QC. The seed has 1048 (no region) and 1049 (QC).
        await using var shop = new Shop(configureVetoable: v => v
            .AddRowScope<Order>(who => who.Id == "priya" ? o => o.Region == "QC" : o => true)
            .AddRowScope<Refund, Order>(r => r.Order)
            .AllRows<TaxRate>().AllRows<Shipment>().AllRows<ShipmentLine>().AllRows<UserRole>().AllRows<Attachment>().AllRows<Parcel>().AllRows<Courier>().AllRows<Ledger>().AllRows<Contact>());
        Assert.True(await Sees(shop, New("Refund", ("OrderId", "1049"), ("Amount", "5"))));   // its parent is hers
        Assert.False(await Sees(shop, New("Refund", ("OrderId", "1048"), ("Amount", "5"))));  // its parent is not
        Assert.False(await Sees(shop, New("Refund", ("OrderId", "999999"), ("Amount", "5")))); // no such parent: nothing to see it through
        Assert.False(await Sees(shop, New("Refund", ("Amount", "5"))));                       // no parent named at all
        Assert.False(await Sees(shop, new EntityChange("Refund", "+1", ChangeKind.Added, [new FieldChange("OrderId", null, "+2") { Ref = "Order" }]))); // a parent that is itself new
        // Marcus's scope lets every order through, so it reads no parent and hides nothing from him: the same rows are his to see.
        // (Such a row is never a suggestion anyway: the dry run's insert fails on the foreign key.)
        var check = (EfRowScopeCheck<ShopDb>)shop.Services.GetRequiredService<IRowScopeCheck>();
        Assert.True(await check.CanSeeChangeAsync(Principal.Human("marcus"), New("Refund", ("OrderId", "1048"), ("Amount", "5")), default));
        Assert.True(await check.CanSeeChangeAsync(Principal.Human("marcus"), New("Refund", ("OrderId", "999999"), ("Amount", "5")), default));
    }

    [Fact]
    public async Task A_field_of_an_owned_type_is_read_by_its_path_and_fails_closed()
    {
        await using var shop = new Shop(configureVetoable: v => v
            .AddRowScope<Parcel>(_ => x => x.Dest.City == "Kyiv")
            .AllRows<Order>().AllRows<Refund>().AllRows<TaxRate>().AllRows<Shipment>().AllRows<ShipmentLine>().AllRows<UserRole>().AllRows<Attachment>().AllRows<Courier>().AllRows<Ledger>().AllRows<Contact>());
        Assert.True(await Sees(shop, New("Parcel", ("Dest.City", "Kyiv"))));
        Assert.False(await Sees(shop, New("Parcel", ("Dest.City", "Lviv"))));
        Assert.False(await Sees(shop, New("Parcel", ("Label", "books")))); // the path is not in the change
    }
}
