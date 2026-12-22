using System.Net;
using System.Net.Http.Json;

namespace Vetoable.AspNetCore.Tests;

/// <summary>Sprint 3 retro break tests: the approvals API (ADR 0010). A red Holds_ is a hole.</summary>
public class S3EndpointBreakTests
{
    private const string P = "/vetoable/changesets";

    private static async Task<HttpStatusCode> Post(WebShop shop, string user, string path, object body)
    {
        using var http = shop.Http(shop.Token(user));
        try { return (await http.PostAsJsonAsync(path, body)).StatusCode; }
        catch (Exception ex) { return (HttpStatusCode)(ex is HttpRequestException ? 599 : 500); }
    }

    [Fact]
    public async Task Holds_a_proposal_without_arguments_is_a_bad_request()
    {
        await using var shop = new WebShop();
        var status = await Post(shop, "jordan", P, new { action = "vetoable.update_fields" });
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task Holds_an_undo_the_database_refuses_is_a_422_not_a_500()
    {
        await using var shop = new WebShop();
        using var jordan = shop.Http(shop.Token("jordan"));
        // Order 1048 has a client key; delete it through update_fields is impossible, so take it back after a field edit instead
        // whose row was deleted since: "no longer exists" is a VetoableException; this checks the generic error path.
        var res = await jordan.PostAsJsonAsync(P, new { action = "vetoable.update_fields", arguments = new { entity = "Order", key = "1048", fields = new { Status = "Lost" } } });
        var cs = await res.Content.ReadFromJsonAsync<PersonChangeSet>(VetoableHttpJson.Options);
        using var priya = shop.Http(shop.Token("priya"));
        await priya.PostAsync($"{P}/{cs!.Id}/approve", null);
        await priya.PostAsync($"{P}/{cs.Id}/apply", null);
        shop.Query(db => { db.Orders.Remove(db.Orders.Single(o => o.Id == 1048)); return db.SaveChanges(); });
        Assert.Equal(422, (int)await Post(shop, "marcus", $"{P}/{cs.Id}/revert", new { }));
    }
}
