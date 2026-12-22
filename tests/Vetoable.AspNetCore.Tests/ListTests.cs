using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0015 §6: the changes list in pages, with views; rights on the server, never an unbounded read.</summary>
public class ListTests
{
    private const string P = "/vetoable/changesets";

    private static async Task<Guid> Propose(WebShop shop, decimal amount) =>
        (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount, reason = "late" } }))
        .Body.GetProperty("id").GetGuid();

    private static async Task<(List<JsonElement> Items, string? Next)> Page(WebShop shop, string user, string query = "")
    {
        var (status, body, _) = await shop.Http(shop.Token(user)).Send(HttpMethod.Get, P + query);
        Assert.Equal(200, status);
        return (body.GetProperty("items").EnumerateArray().ToList(), body.GetProperty("next").GetString());
    }

    private static Guid Id(JsonElement cs) => cs.GetProperty("id").GetGuid();

    [Fact]
    public async Task Pages_hold_every_change_once_newest_first_even_when_one_is_proposed_while_paging()
    {
        await using var shop = new WebShop();
        var all = new List<Guid>();
        for (var i = 1; i <= 7; i++) all.Add(await Propose(shop, i));
        var (first, next) = await Page(shop, "priya", "?limit=3");
        Assert.Equal(3, first.Count);
        var late = await Propose(shop, 8); // newer than the cursor: it is on a fresh first page, not on the next ones
        var seen = new List<JsonElement>(first);
        while (next is not null)
        {
            var (items, after) = await Page(shop, "priya", $"?limit=3&cursor={Uri.EscapeDataString(next)}");
            seen.AddRange(items);
            next = after;
        }
        Assert.Equal(Enumerable.Reverse(all), seen.Select(Id)); // proposed one after another: newest first, each once
        Assert.DoesNotContain(late, seen.Select(Id));
        Assert.Equal(late, Id((await Page(shop, "priya", "?limit=3")).Items[0]));
    }

    [Fact]
    public async Task Waiting_for_me_is_pending_and_mine_to_approve_now()
    {
        await using var shop = new WebShop();
        var (a, b, c) = (await Propose(shop, 1), await Propose(shop, 2), await Propose(shop, 3));
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{a}/approve", new { }); // 1 of 2: still Pending
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{c}/reject", new { reason = "no" });
        Assert.Equal([b], (await Page(shop, "priya", "?view=waiting-for-me")).Items.Select(Id));
        Assert.Equal([b, a], (await Page(shop, "marcus", "?view=waiting-for-me")).Items.Select(Id));
        Assert.Empty((await Page(shop, "jordan", "?view=waiting-for-me")).Items); // the author never approves
        Assert.All((await Page(shop, "marcus", "?view=waiting-for-me")).Items, cs => Assert.True(cs.GetProperty("canApprove").GetBoolean()));
    }

    [Fact]
    public async Task Mine_is_what_I_asked_for_an_agent_acting_for_me_included()
    {
        await using var shop = new WebShop();
        var mine = new[] { await Propose(shop, 1), await Propose(shop, 2) };
        var call = shop.Services.GetRequiredService<ActionRegistry>().CallJson("refunds.issue", """{"orderId":1048,"amount":3,"reason":"late"}""");
        var viaAgent = await shop.Services.GetRequiredService<ChangeSetService>()
            .ProposeAsync(call, Principal.Human("jordan").Via(Principal.Agent("agent:refunds")), InitiatorKind.Agent);
        Assert.Equal([viaAgent.Id, mine[1], mine[0]], (await Page(shop, "jordan", "?view=mine")).Items.Select(Id));
        Assert.Empty((await Page(shop, "priya", "?view=mine")).Items);
        Assert.Equal(3, (await Page(shop, "priya")).Items.Count); // she sees them all as an approver
    }

    [Fact]
    public async Task Rights_are_checked_on_the_server_in_at_most_five_store_pages_per_request()
    {
        await using var shop = new WebShop();
        for (var i = 1; i <= 12; i++) await Propose(shop, i);
        var (none, next) = await Page(shop, "bob", "?limit=2"); // bob may see none of them
        Assert.Empty(none);
        Assert.NotNull(next); // 5 passes x 2 read, 2 left: the request stopped instead of reading on
        var (rest, end) = await Page(shop, "bob", $"?limit=2&cursor={Uri.EscapeDataString(next)}");
        Assert.Empty(rest);
        Assert.Null(end);
        Assert.Equal(12, (await Page(shop, "priya", "?limit=100")).Items.Count);
    }

    [Fact]
    public async Task When_the_last_change_of_a_short_store_page_fills_the_page_next_is_null()
    {
        await using var shop = new WebShop();
        var (a, b, c) = (await Propose(shop, 1), await Propose(shop, 2), await Propose(shop, 3));
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{b}/approve", new { }); // 1 of 2: no longer waiting for her
        // Store page 1: [c, b] keeps c; store page 2: [a] is short and its last change fills the page - the end (review B-4).
        var (items, next) = await Page(shop, "priya", "?view=waiting-for-me&limit=2");
        Assert.Equal([c, a], items.Select(Id));
        Assert.Null(next);
    }

    [Fact]
    public async Task Status_filters_and_the_default_is_open_changes()
    {
        await using var shop = new WebShop();
        var (open, rejected) = (await Propose(shop, 1), await Propose(shop, 2));
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{rejected}/reject", new { reason = "no" });
        Assert.Equal([open], (await Page(shop, "priya")).Items.Select(Id));
        Assert.Equal([rejected], (await Page(shop, "priya", "?status=Rejected")).Items.Select(Id));
        Assert.Equal([rejected, open], (await Page(shop, "priya", "?status=pending,rejected")).Items.Select(Id));
    }

    [Theory]
    [InlineData("?view=everything")] [InlineData("?limit=0")] [InlineData("?limit=101")] [InlineData("?cursor=nonsense")]
    [InlineData("?cursor=MTIz")] [InlineData("?view=waiting-for-me&status=Pending")] [InlineData("?status=1")] [InlineData("?status=Pending,Nope")]
    public async Task A_bad_query_is_a_bad_request(string query)
    {
        await using var shop = new WebShop();
        var (status, body, _) = await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, P + query);
        Assert.Equal(400, status);
        Assert.Equal("bad-request", body.GetProperty("code").GetString());
    }
}
