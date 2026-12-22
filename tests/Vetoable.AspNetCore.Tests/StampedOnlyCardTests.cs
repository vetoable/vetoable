using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0028 §3: the card marks a row whose only changes are stamped fields that stay set, so the window can fold it; a transition is never folded.</summary>
public class StampedOnlyCardTests
{
    private static PersonEntityChange Card(WebShop shop, EntityChange change) =>
        PersonCard.Entity(change, new PersonCard.Sources(null, shop.Services.GetRequiredService<SemanticModel>(), null), null);

    private static EntityChange Row(params FieldChange[] fields) => new("Ledger", "2", ChangeKind.Modified, fields);

    [Fact]
    public async Task A_row_of_stamps_that_stay_set_is_stamped_only()
    {
        await using var shop = new WebShop();
        var row = Card(shop, Row(new FieldChange("ExpiresAt", "(set when applied)", "(set when applied)"), new FieldChange("LastModified", "(set when applied)", "(set when applied)")));
        Assert.True(row.StampedOnly);
        Assert.All(row.Fields, f => Assert.Equal("(set when applied)", f.After)); // never a value
    }

    [Fact]
    public async Task A_stamp_from_empty_to_set_or_back_is_a_change_and_is_not_folded()
    {
        await using var shop = new WebShop();
        Assert.False(Card(shop, Row(new FieldChange("DeletedAt", null, "(set when applied)"))).StampedOnly); // marked deleted
        Assert.False(Card(shop, Row(new FieldChange("DeletedAt", "(set when applied)", null))).StampedOnly); // restored
    }

    [Fact]
    public async Task A_row_with_any_other_field_or_of_another_kind_is_not_stamped_only()
    {
        await using var shop = new WebShop();
        Assert.False(Card(shop, Row(new FieldChange("Title", "a", "b"), new FieldChange("LastModified", "(set when applied)", "(set when applied)"))).StampedOnly);
        Assert.False(Card(shop, new EntityChange("Ledger", "+1", ChangeKind.Added, [new FieldChange("LastModified", null, "(set when applied)")])).StampedOnly);
        Assert.False(Card(shop, new EntityChange("Order", "1", ChangeKind.Modified, [new FieldChange("Status", "a", "b")])).StampedOnly); // nothing stamped there
    }
}
