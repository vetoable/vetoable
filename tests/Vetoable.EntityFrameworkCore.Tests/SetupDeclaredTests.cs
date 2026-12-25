using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0030 §6: what the settings page reads about the setup - per entity the row rule and what was declared about it and its
/// fields, each with where it was said (the attribute, vetoable.json, or a default of Vetoable's own).
/// </summary>
public class SetupDeclaredTests
{
    private static IReadOnlyList<SetupEntity> Entities(Shop shop) => shop.Services.GetRequiredService<VetoableSetup>().Entities;

    private static string Said(IEnumerable<SetupMark> marks) => string.Join(", ", marks.Select(m => $"{m.What} by {m.Source}" + (m.Detail is null ? "" : $" ({m.Detail})")));

    /// <summary>One line per field that has something declared, in the order the page lists them.</summary>
    private static string[] Fields(SetupEntity e) => e.Fields.Select(f => $"{f.Name}: {Said(f.Marks)}").ToArray();

    private static Shop WithJson(string entities, Action<VetoableBuilder>? more = null) =>
        new(configureVetoable: v => { v.Json = VetoableJson.Parse($$"""{ "entities": { {{entities}} } }"""); more?.Invoke(v); });

    [Fact]
    public async Task Attributes_are_listed_per_field_with_the_attribute_as_their_source()
    {
        await using var shop = new Shop();
        var order = Entities(shop).Single(e => e.Name == "Order");
        Assert.Empty(order.Marks);
        // Only fields with something declared, by name; Id, Paid and Refunded say nothing and are not listed.
        Assert.Equal(
        [
            "Customer: sensitive by attribute, direct-edit by attribute",
            "InternalNote: hidden by attribute",
            "Region: direct-edit by attribute",
            "Status: direct-edit by attribute",
        ], Fields(order));
        var taxRate = Entities(shop).Single(e => e.Name == "TaxRate");
        Assert.Equal("read-only by attribute", Said(taxRate.Marks));
        Assert.Empty(taxRate.Fields);
        Assert.False(order.Package);
        Assert.False(order.JoinTable);
    }

    [Fact]
    public async Task A_stamped_field_says_its_kind_and_an_owned_part_is_listed_by_its_path()
    {
        await using var shop = new Shop();
        Assert.Equal(
        [
            "CreatedAt: stamped by attribute (time)",
            "DeletedAt: stamped by attribute (time)",
            "ExpiresAt: stamped by attribute (time)",
            "LastModified: stamped by attribute (time)",
            "LastModifiedBy: stamped by attribute (person)",
            "Version: stamped by attribute (token)",
        ], Fields(Entities(shop).Single(e => e.Name == "Ledger")));
        // [Sensitive] sits on the owned address class: every path that uses it is listed under the owner.
        Assert.Equal(
        [
            "Dest.Street: sensitive by attribute",
            "Dest.ZipCode: sensitive by attribute",
            "Pickup.Street: sensitive by attribute",
            "Pickup.ZipCode: sensitive by attribute",
        ], Fields(Entities(shop).Single(e => e.Name == "Parcel")));
    }

    [Fact]
    public async Task The_list_is_the_apps_entities_by_name_without_owned_parts_join_tables_or_Vetoables_own_tables()
    {
        await using var shop = new Shop();
        Assert.Equal(
            ["Attachment", "Contact", "Courier", "Label", "Ledger", "Order", "Parcel", "Refund", "Shipment", "ShipmentLine", "TaxRate", "UserRole"],
            Entities(shop).Select(e => e.Name));
        Assert.All(Entities(shop), e => Assert.Equal((RowScopeKind.None, null), (e.RowScope, e.RowScopeParent)));
    }

    [Fact]
    public async Task What_vetoable_json_says_is_listed_with_the_file_as_its_source()
    {
        await using var shop = WithJson("""
            "Label": { "hidden": true },
            "Refund": { "readOnly": true, "fields": { "Reason": { "sensitive": true, "readOnly": true }, "Amount": { "hidden": true } } },
            "Attachment": { "fields": { "Price": { "directEdit": true } } },
            "Shipment": { "fields": { "CreatedAt": { "stamped": "time" } } }
            """);
        var all = Entities(shop);
        Assert.Equal("hidden by vetoable.json", Said(all.Single(e => e.Name == "Label").Marks));
        var refund = all.Single(e => e.Name == "Refund");
        Assert.Equal("read-only by vetoable.json", Said(refund.Marks));
        Assert.Equal(["Amount: hidden by vetoable.json", "Reason: read-only by vetoable.json, sensitive by vetoable.json"], Fields(refund));
        Assert.Equal(["Price: direct-edit by vetoable.json"], Fields(all.Single(e => e.Name == "Attachment")));
        Assert.Equal(["CreatedAt: stamped by vetoable.json (time)"], Fields(all.Single(e => e.Name == "Shipment")));
        // What the file does not say about an entity stays unsaid.
        Assert.Empty(all.Single(e => e.Name == "Courier").Marks);
        Assert.Empty(all.Single(e => e.Name == "Shipment").Marks);
    }

    [Fact]
    public async Task The_attribute_is_named_when_both_say_it_and_a_false_in_the_file_declares_nothing()
    {
        await using var shop = WithJson("""
            "Order": { "hidden": false, "readOnly": false, "fields": { "InternalNote": { "hidden": true }, "Customer": { "sensitive": true }, "Paid": { "hidden": false, "readOnly": false, "sensitive": false, "directEdit": false } } },
            "TaxRate": { "readOnly": true }
            """);
        var order = Entities(shop).Single(e => e.Name == "Order");
        Assert.Empty(order.Marks);
        Assert.Contains("InternalNote: hidden by attribute", Fields(order));
        Assert.Contains("Customer: sensitive by attribute, direct-edit by attribute", Fields(order));
        Assert.DoesNotContain(order.Fields, f => f.Name == "Paid");
        Assert.Equal("read-only by attribute", Said(Entities(shop).Single(e => e.Name == "TaxRate").Marks));
    }

    [Fact]
    public async Task Row_rules_are_listed_by_kind_and_a_child_names_its_parent()
    {
        await using var shop = new Shop(configureVetoable: v => v
            .AddRowScope<Order>(p => o => o.Region == "ON")
            .AddRowScope<Refund, Order>(r => r.Order)
            .AllRows<TaxRate>());
        var all = Entities(shop).ToDictionary(e => e.Name);
        Assert.Equal((RowScopeKind.Rule, null), (all["Order"].RowScope, all["Order"].RowScopeParent));
        Assert.Equal((RowScopeKind.ViaParent, "Order"), (all["Refund"].RowScope, all["Refund"].RowScopeParent));
        Assert.Equal((RowScopeKind.AllRows, null), (all["TaxRate"].RowScope, all["TaxRate"].RowScopeParent));
        Assert.Equal((RowScopeKind.None, null), (all["Label"].RowScope, all["Label"].RowScopeParent));
        // The marks are still there beside the rule.
        Assert.Equal("read-only by attribute", Said(all["TaxRate"].Marks));
        Assert.Contains("InternalNote: hidden by attribute", Fields(all["Order"]));
    }

    [Fact]
    public async Task An_entity_without_a_class_is_listed_only_when_a_rule_is_declared_for_it_by_name()
    {
        await using var shop = new Shop(configureVetoable: v => v
            .AddRowScope("Memo", p => m => (string)m["Tenant"] == "north")
            .AllRows("OrderPin"));
        var all = Entities(shop);
        // After the entities with a class, by name; LabelOrder (the many-to-many table) has no rule and stays out.
        Assert.Equal(["Memo", "OrderPin"], all.Skip(all.Count - 2).Select(e => e.Name));
        Assert.Equal("UserRole", all[^3].Name);
        Assert.DoesNotContain(all, e => e.Name == "LabelOrder");
        var (memo, pin) = (all[^2], all[^1]);
        Assert.Equal((RowScopeKind.Rule, false), (memo.RowScope, memo.JoinTable));     // no foreign keys: judged by its own rule only
        Assert.Equal((RowScopeKind.AllRows, true), (pin.RowScope, pin.JoinTable));     // links an order and a label: judged by both ends too
        Assert.All([memo, pin], e =>
        {
            Assert.Null(e.RowScopeParent);
            Assert.Empty(e.Marks);
            Assert.Empty(e.Fields);
            Assert.False(e.Package);
        });
    }

    [Fact]
    public async Task A_packages_own_entity_is_listed_only_for_what_it_marks_technical()
    {
        await using var shop = new Shop(extra: s => { s.AddVetoablePackage(new FakePackage(1)); s.AddVetoablePackage(new GuidPackage(1)); });
        var all = Entities(shop);
        var gate = all.Single(e => e.Name == "FakeGate");   // [Technical] on the class
        Assert.True(gate.Package);
        Assert.Equal("technical by attribute", Said(gate.Marks));
        Assert.Empty(gate.Fields);
        var note = all.Single(e => e.Name == "FakeNote");   // [Technical] on one field
        Assert.True(note.Package);
        Assert.Empty(note.Marks);
        Assert.Equal(["Epoch: technical by attribute"], Fields(note));
        Assert.Equal((RowScopeKind.None, null, false), (note.RowScope, note.RowScopeParent, note.JoinTable));
        Assert.DoesNotContain(all, e => e.Name == "GuidThing");                     // a package entity that marks nothing
        Assert.DoesNotContain(all, e => e.Name.EndsWith("Row", StringComparison.Ordinal)); // Vetoable's own tables
        Assert.Equal(all.Select(e => e.Name).Order(StringComparer.Ordinal), all.Select(e => e.Name)); // in one list with the app's, by name
        Assert.False(all.Single(e => e.Name == "Order").Package);
    }

    private static (ServiceProvider Sp, SqliteConnection Db) Logs(string? json = null)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var s = new ServiceCollection();
        s.AddDbContext<LogsDb>(o => o.UseSqlite(connection));
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<LogsDb>(v => { if (json is not null) v.UseJson(json); });
        return (s.BuildServiceProvider(), connection);
    }

    [Fact]
    public async Task A_log_table_hidden_by_default_says_why_and_the_file_can_show_it_again_or_hide_it_itself()
    {
        var (sp, db) = Logs("""{ "entities": { "OutboxRecord": { "hidden": false }, "Envelope": { "hidden": true } } }""");
        await using var _ = sp; await using var __ = db;
        var all = sp.GetRequiredService<VetoableSetup>().Entities.ToDictionary(e => e.Name);
        Assert.Equal("hidden by default (its name IntegrationEventLogEntry)", Said(all["IntegrationEventLogEntry"].Marks));
        Assert.Empty(all["OutboxRecord"].Marks);                                   // "hidden": false shows it again
        Assert.Equal("hidden by vetoable.json", Said(all["Envelope"].Marks));      // said by the app: no default to explain
        Assert.Empty(all["EventVenue"].Marks);                                     // not a log
        Assert.Empty(all["CatalogItem"].Marks);

        var (plainSp, plainDb) = Logs();
        await using var ___ = plainSp; await using var ____ = plainDb;
        var plain = plainSp.GetRequiredService<VetoableSetup>().Entities.ToDictionary(e => e.Name);
        Assert.Equal("hidden by default (its name OutboxRecord)", Said(plain["OutboxRecord"].Marks));
        Assert.Equal("hidden by default (its table wolverine_outgoing_envelopes)", Said(plain["Envelope"].Marks));
    }

    [Fact]
    public async Task The_page_is_told_where_vetoable_json_came_from_and_only_the_files_name()
    {
        var builder = new VetoableBuilder { Json = VetoableJson.Parse("{}") };
        var fromFile = new VetoableSetup(builder, Path.Combine(Path.GetTempPath(), "shop", "vetoable.json"), () => []);
        Assert.Equal(("file", "vetoable.json"), (fromFile.JsonSource, fromFile.JsonFileName));
        Assert.Same(builder.Json, fromFile.Json);
        var inCode = new VetoableSetup(builder, null, () => []);
        Assert.Equal(("code", null), (inCode.JsonSource, inCode.JsonFileName));
        var none = new VetoableSetup(new VetoableBuilder(), null, () => []);
        Assert.Equal(("none", null, null), (none.JsonSource, none.JsonFileName, none.Json));

        // As AddVetoable registers it: the file given in code is "code", and the entities are read once.
        await using var shop = WithJson("\"Label\": { \"hidden\": true }");
        var setup = shop.Services.GetRequiredService<VetoableSetup>();
        Assert.Equal(("code", null), (setup.JsonSource, setup.JsonFileName));
        Assert.Same(setup.Entities, setup.Entities);
    }
}
