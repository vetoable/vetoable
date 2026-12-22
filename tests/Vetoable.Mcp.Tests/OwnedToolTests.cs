using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Mcp.Tests;

/// <summary>ADR 0027 §4: the tools an agent reads with (describe, query, get) mask a sensitive field of an owned type, and refuse to filter by it.</summary>
public class OwnedToolTests
{
    private const string Marker = "17 Marker Street";

    private static Shop NewShop()
    {
        var shop = new Shop(extra: s => s.AddMcpServer().WithVetoableTools(o => o.AgentId = "agent:mcp"));
        shop.Query(db =>
        {
            db.Add(new Parcel { Id = 7, Label = "books", Dest = new ParcelAddress { Street = Marker, ZipCode = "90210", City = "Kyiv" }, Sender = new ParcelContact { Name = "Sam", Phone = "5" } });
            return db.SaveChanges();
        });
        return shop;
    }

    private static async Task<string> Call(Shop shop, string tool, object args)
    {
        var dict = JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        var fn = shop.Services.GetRequiredService<VetoableToolset>().CreateTools().Single(t => t.Name == tool);
        return JsonSerializer.SerializeToElement(await fn.InvokeAsync(new AIFunctionArguments(dict))).GetRawText();
    }

    [Fact]
    public async Task Describe_query_and_get_never_return_an_owned_sensitive_value()
    {
        await using var shop = NewShop();
        var texts = new[]
        {
            await Call(shop, "describe_model", new { }),
            await Call(shop, "describe_entity", new { entity = "Parcel" }),
            await Call(shop, "query", new { entity = "Parcel" }),
            await Call(shop, "query", new { entity = "Parcel", filters = new[] { new { field = "Dest.City", op = "eq", value = "Kyiv" } } }),
            await Call(shop, "get", new { entity = "Parcel", key = "7" }),
        };
        foreach (var text in texts) Assert.DoesNotContain(Marker, text);
        Assert.Contains("Dest.Street", texts[1]); // described: the agent knows the field exists
        using var row = JsonDocument.Parse(texts[4]);
        Assert.Equal(("***", "Kyiv"), (row.RootElement.GetProperty("Dest.Street").GetString(), row.RootElement.GetProperty("Dest.City").GetString()));
        Assert.Contains("Kyiv", texts[3]); // an owned field that is not sensitive can still be filtered by
    }

    [Fact]
    public async Task Filtering_or_sorting_by_an_owned_sensitive_field_is_refused()
    {
        await using var shop = NewShop();
        var byValue = await Call(shop, "query", new { entity = "Parcel", filters = new[] { new { field = "Dest.Street", op = "eq", value = Marker } } });
        var bySort = await Call(shop, "query", new { entity = "Parcel", orderBy = "Dest.ZipCode" });
        foreach (var text in new[] { byValue, bySort })
        {
            Assert.Contains("sensitive", text);
            Assert.DoesNotContain(Marker, text.Replace($"\"{Marker}\"", "")); // the answer does not repeat what was asked either
        }
    }
}
