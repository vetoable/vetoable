using System.Text.Json;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0015 §4 (design §8): a write that rides on a cookie must say X-Vetoable-Request, or nothing happens.</summary>
public class CsrfTests
{
    private const string P = "/vetoable/changesets";
    private static readonly object Refund = new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 20m, reason = "damaged" } };

    private static async Task<string> Status(WebShop shop, Guid id) =>
        (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, $"{P}/{id}")).Body.GetProperty("status").GetString()!;

    [Fact]
    public async Task A_cookie_proposal_without_the_header_is_403_and_proposes_nothing()
    {
        await using var shop = CookieShop.Create();
        var jordan = shop.Browser("jordan");
        var (status, body, _) = await jordan.Send(HttpMethod.Post, P, Refund, csrf: false);
        Assert.Equal(403, status);
        Assert.Equal("csrf-header-missing", body.GetProperty("code").GetString());
        Assert.Equal(0, (await jordan.Send(HttpMethod.Get, P)).Body.GetProperty("items").GetArrayLength()); // reading needs no header
        Assert.Equal(201, (await jordan.Send(HttpMethod.Post, P, Refund)).Status);
    }

    [Theory]
    [InlineData("approve")] [InlineData("reject")] [InlineData("withdraw")] [InlineData("apply")] [InlineData("revert")]
    public async Task Every_cookie_decision_without_the_header_is_403_and_changes_nothing(string decision)
    {
        await using var shop = CookieShop.Create();
        var id = (await shop.Browser("jordan").Send(HttpMethod.Post, P, Refund)).Body.GetProperty("id").GetGuid();
        var who = decision == "withdraw" ? "jordan" : "priya";
        var (status, body, _) = await shop.Browser(who).Send(HttpMethod.Post, $"{P}/{id}/{decision}", new { reason = "x" }, csrf: false);
        Assert.Equal(403, status);
        Assert.Equal("csrf-header-missing", body.GetProperty("code").GetString());
        Assert.Equal("Pending", await Status(shop, id));
        Assert.Equal(200, (await shop.Browser("priya").Send(HttpMethod.Post, $"{P}/{id}/approve", new { })).Status);
    }

    [Fact]
    public async Task Only_a_bearer_token_is_exempt_not_another_authorization_header_next_to_the_cookie()
    {
        await using var shop = CookieShop.Create();
        Assert.Equal(201, (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, Refund, csrf: false)).Status);
        var withBasic = shop.Browser("jordan");
        withBasic.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Negotiate abc");
        var (status, body, _) = await withBasic.Send(HttpMethod.Post, P, Refund, csrf: false);
        Assert.Equal(403, status);
        Assert.Equal("csrf-header-missing", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_empty_header_is_no_header_and_anyone_unknown_is_401_first()
    {
        await using var shop = CookieShop.Create();
        using var req = new HttpRequestMessage(HttpMethod.Post, P) { Content = System.Net.Http.Json.JsonContent.Create(Refund) };
        req.Headers.TryAddWithoutValidation(VetoableCsrf.Header, " ");
        var res = await shop.Browser("jordan").SendAsync(req);
        Assert.Equal(403, (int)res.StatusCode);
        var anonymous = await shop.Http(null).Send(HttpMethod.Post, P, Refund, csrf: false);
        Assert.Equal(401, anonymous.Status);
        Assert.Equal("unauthenticated", anonymous.Body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Reads_and_the_shared_event_stream_need_no_header()
    {
        await using var shop = CookieShop.Create();
        var id = (await shop.Browser("jordan").Send(HttpMethod.Post, P, Refund)).Body.GetProperty("id").GetGuid();
        Assert.Equal(200, (await shop.Browser("priya").Send(HttpMethod.Get, $"{P}/{id}", csrf: false)).Status);
        using var stream = await shop.Browser("priya").GetAsync("/vetoable/events", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(200, (int)stream.StatusCode);
        Assert.Equal(JsonValueKind.Array, (await shop.Browser("priya").Send(HttpMethod.Get, P, csrf: false)).Body.GetProperty("items").ValueKind);
    }
}
