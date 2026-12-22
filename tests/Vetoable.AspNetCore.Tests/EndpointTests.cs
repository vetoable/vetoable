using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Vetoable.AspNetCore.Tests;

/// <summary>Sprint 3, T7.1 and T7.3 (ADR 0010): the approvals API for people on a real host with JWT.</summary>
public class EndpointTests
{
    private const string P = "/vetoable/changesets";
    private static readonly JsonSerializerOptions Web = VetoableHttpJson.Options; // the API's JSON (ADR 0015 §2)

    private static async Task<(HttpStatusCode Status, PersonChangeSet? Body, string Raw)> Send(WebShop shop, string? user, HttpMethod method, string path, object? body = null, string? actor = null)
    {
        using var http = shop.Http(user is null ? null : shop.Token(user, actor));
        using var req = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var res = await http.SendAsync(req);
        var raw = await res.Content.ReadAsStringAsync();
        PersonChangeSet? cs = null;
        if (res.IsSuccessStatusCode && raw.StartsWith('{')) cs = JsonSerializer.Deserialize<PersonChangeSet>(raw, Web);
        return (res.StatusCode, cs, raw);
    }

    private static Task<(HttpStatusCode Status, PersonChangeSet? Body, string Raw)> Propose(WebShop shop, string user, decimal amount) =>
        Send(shop, user, HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount, reason = "damaged" } });

    [Fact]
    public async Task A_person_proposes_two_others_approve_one_applies_maker_checker()
    {
        await using var shop = new WebShop();
        var (status, cs, raw) = await Propose(shop, "jordan", 20m);
        Assert.True(status == HttpStatusCode.Created, raw);
        Assert.Equal("Pending", cs!.Status);
        Assert.Equal("Human", cs.Initiator);
        Assert.True(cs.CanWithdraw);
        Assert.False(cs.CanApprove); // maker is no checker
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(shop, "jordan", HttpMethod.Post, $"{P}/{cs.Id}/approve")).Status);

        var list = JsonSerializer.Deserialize<ChangeSetPage>(await shop.Http(shop.Token("priya")).GetStringAsync(P), Web)!;
        Assert.True(Assert.Single(list.Items).CanApprove);
        Assert.Equal(1, (await Send(shop, "priya", HttpMethod.Post, $"{P}/{cs.Id}/approve", new { reason = "ok" })).Body!.Approvals);
        Assert.Equal(422, (int)(await Send(shop, "priya", HttpMethod.Post, $"{P}/{cs.Id}/approve")).Status); // already decided
        var approved = (await Send(shop, "marcus", HttpMethod.Post, $"{P}/{cs.Id}/approve")).Body!;
        Assert.Equal("Approved", approved.Status);
        Assert.True(approved.CanApply);
        Assert.Equal("Applied", (await Send(shop, "marcus", HttpMethod.Post, $"{P}/{cs.Id}/apply")).Body!.Status);
        Assert.Equal(20m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
        var details = (await Send(shop, "jordan", HttpMethod.Get, $"{P}/{cs.Id}")).Body!;
        Assert.Contains(details.Decisions, d => d.ApproverId == "priya" && d.Reason == "ok");
        Assert.Contains(details.Changes, c => c.Entity == "Refund");
    }

    [Fact]
    public async Task People_outside_see_nothing_agents_and_anonymous_get_401()
    {
        await using var shop = new WebShop();
        var (_, cs, _) = await Propose(shop, "jordan", 20m);
        Assert.Empty(JsonSerializer.Deserialize<ChangeSetPage>(await shop.Http(shop.Token("bob")).GetStringAsync(P), Web)!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(shop, "bob", HttpMethod.Get, $"{P}/{cs!.Id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(shop, "bob", HttpMethod.Post, $"{P}/{cs.Id}/reject", new { reason = "x" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(shop, "priya", HttpMethod.Get, $"{P}/{Guid.NewGuid()}")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(shop, "priya", HttpMethod.Post, $"{P}/{cs.Id}/approve", actor: "agent:refunds")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(shop, null, HttpMethod.Get, P)).Status);
        Assert.Equal("Pending", (await Send(shop, "jordan", HttpMethod.Get, $"{P}/{cs.Id}")).Body!.Status);
    }

    [Fact]
    public async Task The_hosts_rules_hold_over_http_limit_conflict_and_unknown_action()
    {
        await using var shop = new WebShop();
        Assert.Equal(HttpStatusCode.Forbidden, (await Propose(shop, "jordan", 60m)).Status); // support may refund up to 50
        Assert.Equal(422, (int)(await Send(shop, "jordan", HttpMethod.Post, P, new { action = "nope", arguments = new { } })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(shop, "jordan", HttpMethod.Post, P, new { action = "vetoable.revert", arguments = new { changeSetId = Guid.NewGuid() } })).Status);
        var (_, cs, _) = await Propose(shop, "jordan", 20m);
        Assert.Equal("Rejected", (await Send(shop, "priya", HttpMethod.Post, $"{P}/{cs!.Id}/reject", new { reason = "photo needed" })).Body!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(shop, "marcus", HttpMethod.Post, $"{P}/{cs.Id}/approve")).Status);
        Assert.Equal("photo needed", (await Send(shop, "jordan", HttpMethod.Get, $"{P}/{cs.Id}")).Body!.Reason); // people see the reason
    }

    [Fact]
    public async Task The_author_withdraws_and_a_manager_takes_an_applied_change_back()
    {
        await using var shop = new WebShop();
        var (_, first, _) = await Propose(shop, "jordan", 20m);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(shop, "priya", HttpMethod.Post, $"{P}/{first!.Id}/withdraw")).Status);
        Assert.Equal("Withdrawn", (await Send(shop, "jordan", HttpMethod.Post, $"{P}/{first.Id}/withdraw")).Body!.Status);

        var (_, cs, _) = await Send(shop, "jordan", HttpMethod.Post, P,
            new { action = "vetoable.update_fields", arguments = new { entity = "Order", key = "1048", fields = new { Status = "Lost" } } });
        await Send(shop, "priya", HttpMethod.Post, $"{P}/{cs!.Id}/approve");
        if ((await Send(shop, "priya", HttpMethod.Get, $"{P}/{cs.Id}")).Body!.Status == "Pending") await Send(shop, "marcus", HttpMethod.Post, $"{P}/{cs.Id}/approve");
        await Send(shop, "marcus", HttpMethod.Post, $"{P}/{cs.Id}/apply");
        Assert.True((await Send(shop, "priya", HttpMethod.Get, $"{P}/{cs.Id}")).Body!.CanRevert);
        var (status, revert, raw) = await Send(shop, "priya", HttpMethod.Post, $"{P}/{cs.Id}/revert");
        Assert.True(status == HttpStatusCode.OK, raw);
        Assert.Equal(cs.Id, revert!.RevertOf);
        Assert.Equal("Pending", revert.Status);
    }
}
