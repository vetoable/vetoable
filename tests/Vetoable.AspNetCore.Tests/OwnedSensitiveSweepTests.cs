using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0027 §4, the privacy sweep: a marker value sits in an owned sensitive field (Parcel.Dest.Street, Parcel.Pickup.Street).
/// Every output a person or an agent can read - lists, cards, history, audit and its export, the agent's view, the review
/// record, the events - answers without it, while the owner's other fields are still there.
/// </summary>
public class OwnedSensitiveSweepTests
{
    private const string Marker = "17 Marker Street";
    private const string Other = "9 Other Road";
    private const string P = "/vetoable/changesets";

    private static async Task<(WebShop Shop, Guid Shipped, Guid Moved)> Seeded()
    {
        var shop = new WebShop(vetoable: v => v.AddAgentProfile("agent:parcels", ["parcels.ship", "parcels.move"], ["Parcel", "Courier"]));
        var http = shop.Http(shop.Token("jordan"));
        var ship = await http.Send(HttpMethod.Post, P, new { action = "parcels.ship", arguments = new { id = 7, label = "books", street = Marker, zip = "90210", city = "Kyiv", phone = "1" } });
        Assert.Equal(201, ship.Status);
        var shipped = ship.Body.GetProperty("id").GetGuid();
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{shipped}/approve", new { });
        Assert.Equal("Applied", (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{shipped}/apply", new { })).Body.GetProperty("status").GetString());
        // The row now holds the marker; this change moves it, so the marker is also the "before" of a change.
        var move = await http.Send(HttpMethod.Post, P, new { action = "parcels.move", arguments = new { id = 7, street = Other, zip = "10001", reason = $"it left {Marker}" } });
        return (shop, shipped, move.Body.GetProperty("id").GetGuid());
    }

    private static async Task<string> Raw(WebShop shop, string who, string path)
    {
        using var res = await shop.Http(shop.Token(who)).GetAsync(path);
        return $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}";
    }

    [Fact]
    public async Task No_output_carries_an_owned_sensitive_value_to_a_person_without_the_right()
    {
        var (shop, shipped, moved) = await Seeded();
        await using var _ = shop;
        Assert.Equal(Marker, shop.Query(db => db.Parcels.Single().Dest.Street)); // it is really there, and in the audit payloads below
        var paths = new[]
        {
            P, $"{P}/{shipped}", $"{P}/{moved}", $"{P}?status=Applied", "/vetoable/audit", "/vetoable/audit/export", $"/vetoable/audit?changeSetId={shipped}",
            "/vetoable/records/Parcel/summary?key=7", "/vetoable/records/Parcel/history?key=7", "/vetoable/review-record",
            "/vetoable/agents/agent:parcels/view", "/vetoable/agents/agent:parcels/view?for=me", "/vetoable/agents", "/vetoable/meta",
            "/vetoable/agents/runs", "/vetoable/agents/chat/conversations",
        };
        foreach (var who in new[] { "jordan", "priya" })
            foreach (var path in paths)
            {
                var text = await Raw(shop, who, path);
                Assert.True(!text.Contains(Marker, StringComparison.OrdinalIgnoreCase) && !text.Contains("90210", StringComparison.Ordinal),
                    $"{who} GET {path} carries an owned sensitive value:\n{text}");
            }
    }

    [Fact]
    public async Task The_card_shows_owned_fields_under_their_owner_masked_and_the_rest_in_clear()
    {
        var (shop, shipped, moved) = await Seeded();
        await using var _ = shop;
        var card = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"{P}/{moved}")).Body;
        var parcel = card.GetProperty("changes").EnumerateArray().Single();
        Assert.Equal("Parcel", parcel.GetProperty("entity").GetString());
        var street = parcel.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field").GetString() == "Dest.Street");
        Assert.Equal(("***", "***"), (street.GetProperty("before").GetString(), street.GetProperty("after").GetString()));

        var first = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"{P}/{shipped}")).Body.GetProperty("changes").EnumerateArray().Single();
        var city = first.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field").GetString() == "Dest.City");
        Assert.Equal("Kyiv", city.GetProperty("after").GetString());
        Assert.Equal("it left ***", card.GetProperty("summary").GetString()); // the safety net knows the owned value too
    }

    [Fact]
    public async Task The_agents_own_reads_mask_them_too()
    {
        var (shop, shipped, _) = await Seeded();
        await using var _ = shop;
        var view = new AgentView(shop.Services.GetRequiredService<SemanticModel>(),
            new PermissionGate(new AllowAll(), shop.Services.GetRequiredService<AgentProfiles>()), Principal.Human("jordan").Via(Principal.Agent("agent:parcels")));
        var model = JsonSerializer.Serialize(await view.ModelAsync(default));
        Assert.Contains("Dest.Street", model); // described, so the agent knows it exists and that it is sensitive
        var query = shop.Services.GetRequiredService<IVetoableQuery>();
        var rows = await view.RowsAsync("Parcel", await query.QueryAsync(new QueryRequest("Parcel", []), view.Principal, default), default);
        Assert.Equal("***", rows.Single()["Dest.Street"]);
        Assert.Equal("Kyiv", rows.Single()["Dest.City"]);
        var one = await view.RowsAsync("Parcel", [(await query.GetAsync("Parcel", "7", view.Principal, default))!], default);
        Assert.DoesNotContain(Marker, JsonSerializer.Serialize(one));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => view.CheckQueryAsync(new QueryRequest("Parcel", [new QueryFilter("Dest.Street", "eq", JsonSerializer.SerializeToElement(Marker))]), default));
        var changeSet = await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(shipped, default);
        Assert.DoesNotContain(Marker, JsonSerializer.Serialize(await view.ChangeSetAsync(changeSet!, default)));
    }
}
