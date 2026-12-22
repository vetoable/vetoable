namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0015 §5 (design U9): a decision is made on the version the person saw; another version is 412 and nothing happens.</summary>
public class IfMatchTests
{
    private const string P = "/vetoable/changesets";

    private static async Task<(WebShop Shop, Guid Id)> Proposed()
    {
        var shop = new WebShop();
        var (_, body, _) = await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 20m, reason = "damaged" } });
        return (shop, body.GetProperty("id").GetGuid());
    }

    private static HttpClient As(WebShop shop, string user) => shop.Http(shop.Token(user));

    [Fact]
    public async Task The_change_and_every_decision_answer_carry_their_version_as_the_ETag()
    {
        var (shop, id) = await Proposed();
        await using var _ = shop;
        var (_, shown, etag) = await As(shop, "priya").Send(HttpMethod.Get, $"{P}/{id}");
        Assert.Equal($"\"v{shown.GetProperty("version").GetInt64()}\"", etag);
        var (status, approved, after) = await As(shop, "priya").Send(HttpMethod.Post, $"{P}/{id}/approve", new { }, ifMatch: etag);
        Assert.Equal(200, status);
        Assert.Equal($"\"v{approved.GetProperty("version").GetInt64()}\"", after);
        Assert.NotEqual(etag, after);
    }

    [Fact]
    public async Task A_decision_on_a_stale_screen_is_412_with_the_change_as_it_is_now_and_writes_nothing()
    {
        var (shop, id) = await Proposed();
        await using var _ = shop;
        var seen = (await As(shop, "marcus").Send(HttpMethod.Get, $"{P}/{id}")).ETag;  // Marcus opens the change...
        await As(shop, "priya").Send(HttpMethod.Post, $"{P}/{id}/reject", new { reason = "photo, please" }); // ...Priya rejects it
        var (status, problem, etag) = await As(shop, "marcus").Send(HttpMethod.Post, $"{P}/{id}/approve", new { }, ifMatch: seen);
        Assert.Equal(412, status);
        Assert.Equal("version-mismatch", problem.GetProperty("code").GetString());
        var current = problem.GetProperty("current");
        Assert.Equal("Rejected", current.GetProperty("status").GetString());
        Assert.False(current.GetProperty("canApprove").GetBoolean());
        Assert.Equal($"\"v{current.GetProperty("version").GetInt64()}\"", etag);
        var decisions = (await As(shop, "jordan").Send(HttpMethod.Get, $"{P}/{id}")).Body.GetProperty("decisions");
        Assert.Equal(1, decisions.GetArrayLength()); // only Priya's
    }

    [Theory]
    [InlineData("approve", "priya")] [InlineData("reject", "priya")] [InlineData("withdraw", "jordan")]
    public async Task Every_pending_decision_checks_the_version(string decision, string who)
    {
        var (shop, id) = await Proposed();
        await using var _ = shop;
        var (status, problem, _) = await As(shop, who).Send(HttpMethod.Post, $"{P}/{id}/{decision}", new { reason = "x" }, ifMatch: "\"v99\"");
        Assert.Equal(412, status);
        Assert.Equal("Pending", problem.GetProperty("current").GetProperty("status").GetString());
        Assert.Equal(0, (await As(shop, "jordan").Send(HttpMethod.Get, $"{P}/{id}")).Body.GetProperty("decisions").GetArrayLength());
    }

    [Fact]
    public async Task Apply_and_revert_check_the_version_too()
    {
        await using var shop = new WebShop();
        var id = (await As(shop, "jordan").Send(HttpMethod.Post, P,
            new { action = "vetoable.update_fields", arguments = new { entity = "Order", key = "1048", fields = new { Status = "Lost" } } })).Body.GetProperty("id").GetGuid();
        var (_, shown, approved) = await As(shop, "priya").Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        if (shown.GetProperty("status").GetString() == "Pending") approved = (await As(shop, "marcus").Send(HttpMethod.Post, $"{P}/{id}/approve", new { })).ETag;
        Assert.Equal(412, (await As(shop, "marcus").Send(HttpMethod.Post, $"{P}/{id}/apply", ifMatch: "\"v1\"")).Status);
        Assert.Equal("Approved", (await As(shop, "jordan").Send(HttpMethod.Get, $"{P}/{id}")).Body.GetProperty("status").GetString());
        var (status, applied, etag) = await As(shop, "marcus").Send(HttpMethod.Post, $"{P}/{id}/apply", ifMatch: approved);
        Assert.Equal(200, status);
        Assert.Equal("Applied", applied.GetProperty("status").GetString());
        Assert.Equal(412, (await As(shop, "priya").Send(HttpMethod.Post, $"{P}/{id}/revert", ifMatch: approved)).Status);
        var revert = await As(shop, "priya").Send(HttpMethod.Post, $"{P}/{id}/revert", ifMatch: etag);
        Assert.Equal(200, revert.Status);
        Assert.Equal(id.ToString(), revert.Body.GetProperty("revertOf").GetString()); // the ETag is the new change's own
        Assert.Equal($"\"v{revert.Body.GetProperty("version").GetInt64()}\"", revert.ETag);
        // Marcus took it back from the same screen: the original was marked with Priya's revert, so his is 412, not a second revert.
        var twice = await As(shop, "marcus").Send(HttpMethod.Post, $"{P}/{id}/revert", ifMatch: etag);
        Assert.Equal(412, twice.Status);
        Assert.Equal("Applied", twice.Body.GetProperty("current").GetProperty("status").GetString());
        Assert.NotEqual(etag, twice.ETag);
    }

    [Theory]
    [InlineData("W/\"v1\"")] [InlineData("\"1\"")] [InlineData("v1")] [InlineData("\"v1\", \"v2\"")] [InlineData("\"v-1\"")] [InlineData("\"v\"")]
    public async Task A_malformed_If_Match_is_a_bad_request_and_does_nothing(string ifMatch)
    {
        var (shop, id) = await Proposed();
        await using var _ = shop;
        var (status, problem, _) = await As(shop, "priya").Send(HttpMethod.Post, $"{P}/{id}/approve", new { }, ifMatch: ifMatch);
        Assert.Equal(400, status);
        Assert.Equal("bad-request", problem.GetProperty("code").GetString());
        Assert.Equal(0, (await As(shop, "jordan").Send(HttpMethod.Get, $"{P}/{id}")).Body.GetProperty("decisions").GetArrayLength());
    }

    [Fact]
    public async Task Star_and_no_If_Match_decide_unconditionally_as_before()
    {
        var (shop, id) = await Proposed();
        await using var _ = shop;
        Assert.Equal(200, (await As(shop, "priya").Send(HttpMethod.Post, $"{P}/{id}/approve", new { }, ifMatch: "*")).Status);
        Assert.Equal(200, (await As(shop, "marcus").Send(HttpMethod.Post, $"{P}/{id}/approve", new { })).Status);
    }

    [Fact]
    public async Task Someone_who_may_not_see_the_change_gets_404_not_its_state()
    {
        var (shop, id) = await Proposed();
        await using var _ = shop;
        var (status, problem, etag) = await As(shop, "bob").Send(HttpMethod.Post, $"{P}/{id}/approve", new { }, ifMatch: "\"v99\"");
        Assert.Equal(404, status);
        Assert.False(problem.TryGetProperty("current", out var _));
        Assert.Null(etag);
    }
}
