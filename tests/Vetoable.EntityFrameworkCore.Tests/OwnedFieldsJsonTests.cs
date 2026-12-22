using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0027 §3: vetoable.json names a field of an owned type by its path, under its owner, and says it like an attribute does.</summary>
public class OwnedFieldsJsonTests
{
    private static Shop With(string entities) => new(configureVetoable: v => v.Json = VetoableJson.Parse($$"""{ "entities": { {{entities}} } }"""));

    [Fact]
    public async Task A_path_in_vetoable_json_marks_a_field_of_an_owned_type()
    {
        await using var shop = With("\"Parcel\": { \"fields\": { \"Sender.Phone\": { \"sensitive\": true }, \"Sender.Name\": { \"hidden\": true }, \"Dest.City\": { \"description\": \"Where to\" } } }");
        var parcel = shop.Services.GetRequiredService<SemanticModel>().Entity("Parcel")!;
        Assert.True(parcel.Fields.Single(f => f.Name == "Sender.Phone").Sensitive);
        Assert.DoesNotContain(parcel.Fields, f => f.Name == "Sender.Name"); // hidden: not in the agents' model
        Assert.Equal("Where to", parcel.Fields.Single(f => f.Name == "Dest.City").Description);
    }

    [Fact]
    public async Task A_name_the_entity_does_not_have_is_said_at_startup_with_the_way_to_write_it()
    {
        await using var shop = With("\"Parcel\": { \"fields\": { \"Dest.Nope\": { \"sensitive\": true } } }");
        var ex = Assert.Throws<InvalidOperationException>(() => shop.Services.GetRequiredService<SemanticModel>());
        Assert.Contains("vetoable.json names field 'Parcel.Dest.Nope', which the entity does not have", ex.Message);
        Assert.Contains("by its path", ex.Message);
    }

    [Fact]
    public async Task The_attribute_and_vetoable_json_may_not_disagree_for_an_owned_field()
    {
        await using var shop = With("\"Parcel\": { \"fields\": { \"Dest.Street\": { \"sensitive\": false } } }"); // [Sensitive] is on ParcelAddress.Street
        var ex = Assert.Throws<InvalidOperationException>(() => shop.Services.GetRequiredService<SemanticModel>());
        Assert.Contains("Parcel.Dest.Street", ex.Message);
    }

    [Fact]
    public async Task A_part_of_another_type_cannot_be_a_direct_edit()
    {
        await using var shop = With("\"Parcel\": { \"fields\": { \"Dest.City\": { \"directEdit\": true } } }");
        var ex = Assert.Throws<InvalidOperationException>(() => shop.Services.GetRequiredService<SemanticModel>());
        Assert.Contains("Parcel.Dest.City is marked directEdit", ex.Message);
    }

    [Fact]
    public async Task Init_suggests_owned_fields_by_the_same_name_rules_under_their_owner()
    {
        await using var shop = new Shop();
        var parcel = shop.Query(db => VetoableInit.Suggest(db.Model, null)).Entities["Parcel"].Fields;
        Assert.True(parcel["Dest.Street"].Sensitive); // street, zip code and phone: personal
        Assert.True(parcel["Dest.ZipCode"].Sensitive);
        Assert.True(parcel["Pickup.Street"].Sensitive);
        Assert.True(parcel["Sender.Phone"].Sensitive);
        Assert.DoesNotContain("Dest.City", parcel.Keys);
        Assert.Contains("the name 'Dest.Street' looks personal", parcel["Dest.Street"].Source);
    }
}
