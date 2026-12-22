using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

public class HttpMcpTests
{
    private static async Task<JsonElement> Call(McpClient c, string tool, object args)
    {
        var dict = JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        var text = WebShop.Text(await c.CallToolAsync(tool, dict));
        return JsonDocument.Parse(text.StartsWith('{') || text.StartsWith('[') ? text : JsonSerializer.Serialize(text)).RootElement.Clone();
    }

    private static HttpRequestMessage Initialize() => new(HttpMethod.Post, "/mcp")
    {
        Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""",
            System.Text.Encoding.UTF8, "application/json"),
        Headers = { { "Accept", "application/json, text/event-stream" } },
    };

    [Fact]
    public async Task Without_a_token_the_server_answers_401_and_points_to_the_authorization_server()
    {
        await using var shop = new WebShop();
        var r = await shop.Http(null).SendAsync(Initialize());
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Contains("resource_metadata", r.Headers.WwwAuthenticate.ToString()); // RFC 9728: where to get a token

        var meta = await (await shop.Http(null).GetAsync("/.well-known/oauth-protected-resource")).Content.ReadAsStringAsync();
        Assert.Contains(WebShop.Issuer, meta);
    }

    [Fact]
    public async Task Token_for_another_audience_is_rejected()
    {
        await using var shop = new WebShop();
        var r = await shop.Http(shop.Token("jordan", audience: "https://other.test")).SendAsync(Initialize());
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Fact]
    public async Task Jordan_signed_in_proposes_through_the_agent_and_is_the_author()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token("jordan"));

        Assert.Contains((await mcp.ListToolsAsync()), t => t.Name == "refunds_issue");
        var r = await Call(mcp, "refunds_issue", new { orderId = 1048, amount = 20, reason = "damaged" });

        var cs = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(r.GetProperty("changeSetId").GetGuid(), default))!;
        Assert.Equal("jordan", cs.Author.Id);
        Assert.Equal("agent:refunds", cs.Author.Actor!.Id);
        Assert.Equal(0m, shop.Query(db => db.Orders.Single().Refunded));
    }

    [Fact]
    public async Task Delegation_token_from_token_exchange_is_accepted_for_this_agent_only()
    {
        await using var shop = new WebShop();
        await using var ok = await shop.Mcp(shop.Token("jordan", actor: "agent:refunds"));
        Assert.True((await Call(ok, "refunds_issue", new { orderId = 1048, amount = 20, reason = "x" })).TryGetProperty("changeSetId", out _));

        await using var other = await shop.Mcp(shop.Token("jordan", actor: "agent:marketing"));
        Assert.Contains("another agent", (await Call(other, "refunds_issue", new { orderId = 1048, amount = 20, reason = "x" })).GetProperty("error").GetString());
        Assert.Single(shop.Query(db => db.Set<ChangeSetRow>().ToList()));
    }

    [Fact]
    public async Task User_without_the_role_gets_a_refusal_and_nothing_is_stored()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token("bob"));
        Assert.True((await Call(mcp, "refunds_issue", new { orderId = 1048, amount = 20, reason = "x" })).TryGetProperty("error", out _));
        Assert.True((await Call(mcp, "get", new { entity = "Order", key = "1048" })).TryGetProperty("error", out _));
        Assert.Empty(shop.Query(db => db.Set<ChangeSetRow>().ToList()));
    }

    [Fact]
    public async Task Policy_can_read_the_arguments_support_refunds_up_to_50()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token("jordan"));
        Assert.True((await Call(mcp, "refunds_issue", new { orderId = 1048, amount = 80, reason = "x" })).TryGetProperty("error", out _));
        Assert.True((await Call(mcp, "refunds_issue", new { orderId = 1048, amount = 50, reason = "x" })).TryGetProperty("changeSetId", out _));
    }

    [Fact]
    public async Task Roles_are_rechecked_at_apply_from_the_user_directory_R8()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token("jordan"));
        var id = (await Call(mcp, "refunds_issue", new { orderId = 1048, amount = 20, reason = "x" })).GetProperty("changeSetId").GetGuid();
        var vetoable = shop.Services.GetRequiredService<ChangeSetService>();

        await vetoable.ApproveAsync(id, Principal.Human("priya"));
        await vetoable.ApproveAsync(id, Principal.Human("marcus"));
        shop.Users.Roles["jordan"].Clear(); // Jordan moved to another team before apply

        Assert.Equal(ChangeSetStatus.Failed, (await vetoable.ApplyAsync(id)).Status);
        Assert.Equal(0m, shop.Query(db => db.Orders.Single().Refunded));
    }

    [Fact]
    public async Task Only_managers_approve_via_policy()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token("jordan"));
        var id = (await Call(mcp, "refunds_issue", new { orderId = 1048, amount = 20, reason = "x" })).GetProperty("changeSetId").GetGuid();
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Services.GetRequiredService<ChangeSetService>().ApproveAsync(id, Principal.Human("bob")));
    }

    [Fact]
    public async Task Client_credentials_token_of_another_agent_is_refused()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token(sub: "agent:marketing", clientId: "agent:marketing"));
        Assert.Contains("another agent", (await Call(mcp, "get", new { entity = "Order", key = "1048" })).GetProperty("error").GetString());
    }

    // ---- What a check with a real MCP client found (the same through the toolset: Vetoable.Mcp.Tests/RealClientCheckTests) ----

    private static Task<ModelContextProtocol.Protocol.CallToolResult> Raw(McpClient c, string tool, string json) =>
        c.CallToolAsync(tool, JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())).AsTask();

    [Fact]
    public async Task A_refusal_or_an_error_is_isError_for_the_client_with_the_same_words()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token("jordan"));

        // The text is exactly what it was before isError was set: the answer the tool gave, as the MCP server writes JSON.
        var unknown = await Raw(mcp, "query", """{"entity":"Nope"}""");
        Assert.True(unknown.IsError);
        Assert.Equal("{\n  \"error\": \"Unknown entity 'Nope'.\"\n}", WebShop.Text(unknown).ReplaceLineEndings("\n"));

        var missing = await Raw(mcp, "get", """{"entity":"Order","key":"999999"}""");
        Assert.True(missing.IsError);
        Assert.Equal("{\n  \"error\": \"Not found.\"\n}", WebShop.Text(missing).ReplaceLineEndings("\n"));

        var policy = await Raw(mcp, "refunds_issue", """{"orderId":1048,"amount":80,"reason":"x"}"""); // support refunds up to 50
        Assert.True(policy.IsError);

        var badFilters = await Raw(mcp, "query", """{"entity":"Order","filters":["Paid gte 5"]}""");
        Assert.True(badFilters.IsError);
        Assert.Contains("Item 1 of 'filters' must be an object with 'field' (text)", WebShop.Text(badFilters));

        var badArgument = await Raw(mcp, "refunds_issue", """{"orderId":"one","amount":20,"reason":"x"}""");
        Assert.True(badArgument.IsError);
        Assert.Contains("Argument 'orderId' must be a whole number; you sent text.", WebShop.Text(badArgument));
        Assert.DoesNotContain("Exception", WebShop.Text(badArgument));
        Assert.DoesNotContain("Int32", WebShop.Text(badArgument));
        Assert.Empty(shop.Query(db => db.Set<ChangeSetRow>().ToList()));
    }

    [Fact]
    public async Task An_answer_is_not_an_error_and_says_enums_by_name()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token("jordan"));

        var rows = await Raw(mcp, "query", """{"entity":"Order","filters":[{"field":"Paid","op":"gte","value":1}]}""");
        Assert.NotEqual(true, rows.IsError);
        Assert.StartsWith("[", WebShop.Text(rows));

        var entity = await Raw(mcp, "describe_entity", """{"entity":"Order"}""");
        Assert.NotEqual(true, entity.IsError);
        Assert.Contains("\"type\": \"Integer\"", WebShop.Text(entity));
        Assert.DoesNotMatch("\"(type|kind)\": \\d", WebShop.Text(entity));

        var proposed = await Raw(mcp, "refunds_issue", """{"orderId":1048,"amount":20,"reason":"x"}""");
        Assert.NotEqual(true, proposed.IsError);
        Assert.Contains("\"kind\": \"Added\"", WebShop.Text(proposed));
        Assert.Contains("\"kind\": \"Modified\"", WebShop.Text(proposed));
        Assert.DoesNotMatch("\"(type|kind)\": \\d", WebShop.Text(proposed));

        // After a refusal the next call of the same session is a plain answer again.
        Assert.True((await Raw(mcp, "get", """{"entity":"Order","key":"999999"}""")).IsError);
        Assert.NotEqual(true, (await Raw(mcp, "get", """{"entity":"Order","key":"1048"}""")).IsError);
    }

    /// <summary>Who is asking is answered before how it asked: a caller that is refused anyway is not told to fix its arguments.</summary>
    [Fact]
    public async Task A_token_of_another_agent_gets_the_refusal_not_advice_about_its_arguments()
    {
        await using var shop = new WebShop();
        await using var other = await shop.Mcp(shop.Token("jordan", actor: "agent:marketing"));

        var malformed = await Raw(other, "refunds_issue", """{"orderId":"one","amount":{"a":1},"reason":7}""");
        Assert.True(malformed.IsError);
        Assert.Contains("another agent", WebShop.Text(malformed));
        Assert.DoesNotContain("Argument", WebShop.Text(malformed));
        Assert.DoesNotContain("filters", WebShop.Text(await Raw(other, "query", """{"entity":"Order","filters":"x"}""")));
    }

    /// <summary>Calls that run at the same time each get their own mark: a refusal beside an answer marks only itself.</summary>
    [Fact]
    public async Task Calls_at_the_same_time_each_get_their_own_isError()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token("jordan"));

        var calls = Enumerable.Range(0, 60).Select(i => (Refused: i % 2 == 0, Call: Task.Run(() => i % 2 == 0
            ? Raw(mcp, "query", """{"entity":"Nope"}""")
            : Raw(mcp, "describe_entity", """{"entity":"Order"}""")))).ToList();
        await Task.WhenAll(calls.Select(c => c.Call));

        Assert.All(calls, c => Assert.Equal(c.Refused, c.Call.Result.IsError == true));
        Assert.All(calls, c => Assert.Equal(c.Refused, WebShop.Text(c.Call.Result).Contains("\"error\"")));
    }

    [Fact]
    public async Task The_client_is_told_which_tools_only_read_what_a_filter_is_and_two_sentences()
    {
        await using var shop = new WebShop();
        await using var mcp = await shop.Mcp(shop.Token("jordan"));
        var tools = (await mcp.ListToolsAsync()).Select(t => t.ProtocolTool).ToList();

        Assert.Equal(Vetoable.Mcp.VetoableToolset.ReadTools.Order(StringComparer.Ordinal),
            tools.Where(t => t.Annotations?.ReadOnlyHint == true).Select(t => t.Name).Order(StringComparer.Ordinal));
        var refund = tools.Single(t => t.Name == "refunds_issue");
        Assert.False(refund.Annotations!.ReadOnlyHint);
        Assert.False(refund.Annotations.DestructiveHint);
        Assert.Equal("PROPOSE: Refund a customer for an order. Nothing changes until people approve it; you get a ChangeSet id and the diff.", refund.Description);

        var items = tools.Single(t => t.Name == "query").InputSchema.GetProperty("properties").GetProperty("filters").GetProperty("items");
        Assert.Equal("object", items.GetProperty("type").GetString());
        Assert.Equal(["field", "op", "value"], items.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(7, items.GetProperty("properties").GetProperty("op").GetProperty("enum").GetArrayLength());
    }
}
