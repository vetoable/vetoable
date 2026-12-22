using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

public sealed class Plain
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class PlainDb(DbContextOptions<PlainDb> o) : DbContext(o)
{
    public DbSet<Plain> Plains => Set<Plain>();
}

/// <summary>
/// ADR 0019 §4: the field edit exists only when a field is marked; what the startup log says when an action also changes a
/// direct-edit field, and when a profile counts on a field edit that does not exist.
/// </summary>
public class DirectEditNotesTests
{
    [Fact]
    public void A_list_reads_as_people_write_it()
    {
        Assert.Equal("", DirectEdits.And([]));
        Assert.Equal("Price", DirectEdits.And(["Price"]));
        Assert.Equal("Price and Stock", DirectEdits.And(["Price", "Stock"]));
        Assert.Equal("Price, Stock and Name", DirectEdits.And(["Price", "Stock", "Name"]));
    }

    [Fact]
    public void A_field_edit_is_declared_by_an_attribute_on_an_exposed_entity_or_in_vetoable_json()
    {
        Assert.True(DirectEdits.Declared(typeof(ShopDb), null));
        Assert.False(DirectEdits.Declared(typeof(PlainDb), null));
        Assert.False(DirectEdits.Declared(typeof(PlainDb), VetoableJson.Parse("""{ "entities": { "Plain": { "fields": { "Name": { "directEdit": false } } } } }""")));
        Assert.True(DirectEdits.Declared(typeof(PlainDb), VetoableJson.Parse("""{ "entities": { "Plain": { "fields": { "Id": {}, "Name": { "directEdit": true } } } } }""")));
    }

    [Fact]
    public async Task The_log_says_which_actions_also_change_direct_edit_fields()
    {
        await using var shop = new Shop();
        _ = shop.Services.GetRequiredService<SemanticModel>();
        var note = Assert.Single(shop.Services.GetRequiredService<VetoableHealth>().Notes, n => n.StartsWith("Order:", StringComparison.Ordinal));
        Assert.Equal("Order: Customer, Region and Status are edited directly and also through orders.copy_customer. A direct edit does not run those actions' rules or events.", note);
    }

    [Fact]
    public async Task A_profile_that_counts_on_a_field_edit_that_does_not_exist_is_warned_about()
    {
        await using var db = new SqliteConnection("DataSource=:memory:");
        await db.OpenAsync();
        var s = new ServiceCollection();
        s.AddDbContext<PlainDb>(o => o.UseSqlite(db));
        s.AddVetoable<PlainDb>(v => v.AddAgentProfile("agent:editor", [BuiltInActionNames.UpdateFields]).AddAgentProfile("agent:reader", []));
        await using var sp = s.BuildServiceProvider();
        _ = sp.GetRequiredService<SemanticModel>();
        Assert.Equal(["The profile of agent:editor names vetoable.update_fields, but no field is marked directEdit, so that agent has no field edit. "
                      + "Mark the fields it may edit (\"directEdit\": true in vetoable.json, or [DirectEdit]) or take it out of the profile."],
            sp.GetRequiredService<VetoableHealth>().Warnings);
    }
}
