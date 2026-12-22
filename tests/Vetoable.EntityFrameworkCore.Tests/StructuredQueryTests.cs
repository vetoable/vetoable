using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// The agent's read (ADR 0003): structured filters become LINQ, never SQL; every operator means what it says, sorting and the
/// limit apply, and a row is shaped by the semantic model's fields. Unknown entities, fields and operators are refused.
/// </summary>
public class StructuredQueryTests
{
    private static QueryFilter F(string field, string op, object value) => new(field, op, JsonSerializer.SerializeToElement(value));

    private static async Task<List<int>> Ids(Shop shop, string entity, string? orderBy, bool descending, int limit, params QueryFilter[] filters)
    {
        var rows = await shop.Services.GetRequiredService<IVetoableQuery>().QueryAsync(new QueryRequest(entity, filters, orderBy, descending, limit), null, default);
        return rows.Select(r => (int)r["Id"]!).ToList();
    }

    private static async Task<Shop> ShopWithOrders()
    {
        var shop = new Shop();
        shop.Query(db =>
        {
            db.Orders.Add(new Order { Id = 1050, Customer = "Ann", Paid = 50m, Status = "Held", Region = "BC" });
            db.Orders.Add(new Order { Id = 1051, Customer = "Zed", Paid = 100m, Status = "Delivered", Region = "QC" });
            return db.SaveChanges();
        });
        return shop; // 1048 Sam 20 ON, 1049 Bob 100 QC, 1050 Ann 50 BC, 1051 Zed 100 QC
    }

    public static TheoryData<string, object, int[]> Operators => new()
    {
        { "eq", 100, [1049, 1051] }, { "ne", 100, [1048, 1050] }, { "gt", 50, [1049, 1051] }, { "gte", 50, [1049, 1050, 1051] },
        { "lt", 50, [1048] }, { "lte", 50, [1048, 1050] },
    };

    [Theory, MemberData(nameof(Operators))]
    public async Task Each_operator_compares_as_it_says(string op, object value, int[] ids)
    {
        await using var shop = await ShopWithOrders();
        Assert.Equal(ids, await Ids(shop, "Order", "Id", false, 50, F("Paid", op, value)));
    }

    [Fact]
    public async Task Filters_all_apply_text_can_be_searched_and_case_of_a_field_name_does_not_matter()
    {
        await using var shop = await ShopWithOrders();
        Assert.Equal([1049, 1051], await Ids(shop, "Order", "id", false, 50, F("region", "eq", "QC"), F("Paid", "gte", 100)));
        Assert.Equal([1051], await Ids(shop, "Order", null, false, 50, F("Region", "eq", "QC"), F("Customer", "contains", "e")));
        Assert.Equal([1048, 1049], await Ids(shop, "Order", "Id", false, 50, F("Id", "lte", 1049)));
    }

    [Fact]
    public async Task Rows_are_sorted_either_way_and_limited_between_one_and_fifty()
    {
        await using var shop = await ShopWithOrders();
        Assert.Equal([1051, 1050, 1049, 1048], await Ids(shop, "Order", "Id", true, 50));
        Assert.Equal([1048, 1049], await Ids(shop, "Order", "Id", false, 2));
        Assert.Equal([1048], await Ids(shop, "Order", "Id", false, 0));
        Assert.Equal([1048], await Ids(shop, "Order", "Id", false, -5));
        shop.Query(db => { for (var i = 0; i < 60; i++) db.TaxRates.Add(new TaxRate { Id = 100 + i, Region = $"R{i}" }); return db.SaveChanges(); });
        Assert.Equal(IVetoableQuery.MaxLimit, (await Ids(shop, "TaxRate", null, false, 500)).Count);
    }

    [Fact]
    public async Task A_row_has_exactly_the_models_fields_and_get_finds_one_by_its_key()
    {
        await using var shop = await ShopWithOrders();
        var query = shop.Services.GetRequiredService<IVetoableQuery>();
        var model = shop.Services.GetRequiredService<SemanticModel>();
        var row = (await query.QueryAsync(new QueryRequest("Order", [F("Id", "eq", 1050)]), null, default)).Single();
        Assert.Equal(model.Entity("Order")!.Fields.Select(f => f.Name), row.Keys);
        Assert.Equal(("Ann", "Held"), ((string)row["Customer"]!, (string)row["Status"]!));
        Assert.DoesNotContain("InternalNote", row.Keys);
        Assert.Equal("Bob", (await query.GetAsync("Order", "1049", null, default))!["Customer"]);
        Assert.Null(await query.GetAsync("Order", "4242", null, default));
        Assert.Null(await query.GetAsync("Order", "not-a-number", null, default));
        Assert.Null(await query.GetAsync("Order", "99999999999", null, default)); // too large for the key: missing, not an error
    }

    [Fact]
    public async Task Unknown_entities_fields_and_operators_are_refused_with_what_is_wrong()
    {
        await using var shop = await ShopWithOrders();
        var query = shop.Services.GetRequiredService<IVetoableQuery>();
        Task Run(QueryRequest r) => query.QueryAsync(r, null, default);
        Assert.Equal("Unknown entity 'Nope'.", (await Assert.ThrowsAsync<VetoableException>(() => Run(new QueryRequest("Nope", [])))).Message);
        Assert.Equal("Unknown entity 'Nope'.", (await Assert.ThrowsAsync<VetoableException>(() => query.GetAsync("Nope", "1", null, default))).Message);
        Assert.Equal("'Order' has no visible field 'InternalNote'.", (await Assert.ThrowsAsync<VetoableException>(() => Run(new QueryRequest("Order", [F("InternalNote", "eq", "x")])))).Message);
        Assert.Equal("'Order' has no visible field 'Nope'.", (await Assert.ThrowsAsync<VetoableException>(() => Run(new QueryRequest("Order", [], "Nope")))).Message);
        Assert.Equal("Operator 'like' is not supported for 'Status'.", (await Assert.ThrowsAsync<VetoableException>(() => Run(new QueryRequest("Order", [F("Status", "like", "x")])))).Message);
        Assert.Equal("Operator 'contains' is not supported for 'Paid'.", (await Assert.ThrowsAsync<VetoableException>(() => Run(new QueryRequest("Order", [F("Paid", "contains", 1)])))).Message);
    }

    [Fact]
    public void A_json_value_becomes_the_fields_type()
    {
        Assert.Null(EfQuery<ShopDb>.Convert(JsonSerializer.SerializeToElement<object?>(null), typeof(int?)));
        Assert.Equal(42, EfQuery<ShopDb>.Convert(JsonSerializer.SerializeToElement(42), typeof(int?)));
        Assert.Equal(DayOfWeek.Friday, EfQuery<ShopDb>.Convert(JsonSerializer.SerializeToElement("friday"), typeof(DayOfWeek)));
        Assert.Equal(DayOfWeek.Monday, EfQuery<ShopDb>.Convert(JsonSerializer.SerializeToElement(1), typeof(DayOfWeek?)));
        Assert.Equal(12.5m, EfQuery<ShopDb>.Convert(JsonSerializer.SerializeToElement(12.5), typeof(decimal)));
    }
}
