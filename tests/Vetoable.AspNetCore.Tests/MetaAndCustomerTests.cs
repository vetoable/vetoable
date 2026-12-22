using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §9-10: who I am and what the server offers; the customer kind refused by staff endpoints and MCP.</summary>
public class MetaAndCustomerTests
{
    private static Task<(int Status, JsonElement Body, string? ETag)> Get(WebShop shop, string token, string path) => shop.Http(token).Send(HttpMethod.Get, path);

    [Fact]
    public async Task Meta_says_who_I_am_what_is_mapped_and_my_closed_rights()
    {
        await using var shop = new WebShop(b => { b.Configuration["Vetoable:Auditors"] = "priya"; b.Configuration["Vetoable:Admins"] = "nora"; });
        var (status, meta, _) = await Get(shop, shop.Token("priya"), "/vetoable/meta");
        Assert.Equal(200, status);
        Assert.Equal(("0.1.0", "priya", "person"), (meta.GetProperty("apiVersion").GetString(), meta.GetProperty("me").GetProperty("id").GetString(),
            meta.GetProperty("me").GetProperty("kind").GetString()));
        var features = meta.GetProperty("features");
        // events too since E3 is mapped here: /meta reads the VetoableFeature tags of what is really mapped.
        Assert.All(new[] { "changes", "records", "audit", "agentRuns", "agents", "chat", "events" }, f => Assert.True(features.GetProperty(f).GetBoolean(), f));
        var can = meta.GetProperty("can");
        Assert.Equal((true, false, false), (can.GetProperty("readAudit").GetBoolean(), can.GetProperty("viewAgentRuns").GetBoolean(), can.GetProperty("administer").GetBoolean()));
        Assert.True((await Get(shop, shop.Token("nora"), "/vetoable/meta")).Body.GetProperty("can").GetProperty("administer").GetBoolean());
    }

    [Fact]
    public async Task A_customer_reads_meta_as_a_customer_and_every_staff_endpoint_refuses_it()
    {
        await using var shop = new WebShop(b => b.Configuration["Vetoable:Auditors"] = "sam");
        var token = shop.Token("sam", customer: true); // even on the auditors' list
        var meta = (await Get(shop, token, "/vetoable/meta")).Body;
        Assert.Equal("customer", meta.GetProperty("me").GetProperty("kind").GetString());
        Assert.False(meta.GetProperty("can").GetProperty("readAudit").GetBoolean());
        foreach (var path in new[] { "/vetoable/changesets", "/vetoable/records/Order/summary?key=1048", "/vetoable/audit", "/vetoable/agents/runs", "/vetoable/agents" })
            Assert.Equal(401, (await Get(shop, token, path)).Status);
        Assert.Equal(401, (await shop.Http(token).Send(HttpMethod.Post, "/vetoable/agents/chat/conversations")).Status);
        Assert.Equal(401, (await shop.Http(token).Send(HttpMethod.Post, "/vetoable/changesets", new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 1m, reason = "x" } })).Status);
    }

    [Fact]
    public void MCP_refuses_a_customer_token()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "sam"), new Claim("scp", "vetoable"), new Claim(VetoableClaims.Kind, VetoableClaims.Customer)], "jwt"));
        Assert.Contains("customer", Assert.Throws<VetoableForbiddenException>(() => TokenIdentity.ResolveSubject(user, "agent:refunds")).Message);
        Assert.Equal(PrincipalKind.Customer, VetoableClaims.CustomerOrNull(user)!.Kind);
        Assert.Null(ChangeSetEventStream.Person(user));
    }

    [Fact]
    public async Task The_staff_chat_refuses_a_customer_and_a_customers_conversation_never_carries_steps_or_change_refs()
    {
        await using var shop = new WebShop();
        var chat = shop.Services.GetRequiredService<AgentChat>();
        var profiles = shop.Services.GetRequiredService<AgentProfiles>();
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => chat.StartAsync(Principal.Customer("sam"), ChatAudiences.Staff, profiles, default));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => chat.StartAsync(Principal.Human("jordan"), ChatAudiences.Customer, profiles, default));

        var proposed = Guid.NewGuid();
        var c = new AgentConversation
        {
            Id = "c_x", Principal = Principal.Customer("sam").Via(Principal.Agent("agent:customer")), Audience = ChatAudiences.Customer,
            Messages =
            [
                new ChatMessage(ChatRole.User, "my vase broke"),
                new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("a", "get", new Dictionary<string, object?> { ["entity"] = "Order", ["key"] = "1048" })]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("a", JsonDocument.Parse($$"""{"changeSetId":"{{proposed}}"}""").RootElement)]),
                // The server's notice, marked as one (ADR 0008): never sent to a customer.
                new ChatMessage(ChatRole.User, "[Vetoable notification, not a message from the user] The change ...")
                {
                    AdditionalProperties = new AdditionalPropertiesDictionary { ["vetoable.notice"] = $"{proposed:D} Applied" },
                },
                new ChatMessage(ChatRole.Assistant, "We are looking at it."),
            ],
        };
        c.Proposed.Add(proposed);
        var customer = ChatProjection.For(c, ChatAudiences.Customer);
        Assert.Equal(["text", "text"], customer.SelectMany(m => m.Parts).Select(p => p.Kind));
        Assert.DoesNotContain(proposed.ToString(), JsonSerializer.Serialize(customer));
        Assert.Contains(ChatProjection.For(c, ChatAudiences.Staff).SelectMany(m => m.Parts), p => p.Kind == "change-ref"); // staff do see it
    }

    [Fact]
    public void The_staff_chat_gets_each_steps_entity_and_a_refusal_in_the_rules_words_a_customer_neither()
    {
        AgentConversation Of(string audience) => new()
        {
            Id = "c_y", Principal = Principal.Human("jordan").Via(Principal.Agent("agent:refunds")), Audience = audience,
            Messages =
            [
                new ChatMessage(ChatRole.User, "raise the price of the watch"),
                new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("a", "query", new Dictionary<string, object?> { ["entity"] = JsonDocument.Parse("\"Product\"").RootElement })]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("a", JsonDocument.Parse("""{"error":"Unknown entity 'Product'."}""").RootElement)]),
                new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("b", "describe_model", new Dictionary<string, object?>())]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("b", JsonDocument.Parse("""{"entities":[]}""").RootElement)]),
                new ChatMessage(ChatRole.Assistant, "I could not find it."),
            ],
        };
        var parts = ChatProjection.For(Of(ChatAudiences.Staff), ChatAudiences.Staff).SelectMany(m => m.Parts).ToList();
        Assert.Equal(["text", "step", "refused", "step", "text"], parts.Select(p => p.Kind));
        Assert.Equal(("query", "Product"), (parts[1].Name, parts[1].Summary));
        Assert.Equal(("query", "Unknown entity 'Product'."), (parts[2].Name, parts[2].Text));
        Assert.Equal(("describe_model", (string?)null), (parts[3].Name, parts[3].Summary));
        var customer = ChatProjection.For(Of(ChatAudiences.Customer), ChatAudiences.Customer).SelectMany(m => m.Parts);
        Assert.Equal(["text", "text"], customer.Select(p => p.Kind));
    }

    [Fact]
    public async Task MapVetoable_maps_what_the_host_registered_and_meta_says_so()
    {
        async Task<JsonElement> Features(bool agent, Action<WebApplication>? map = null, bool model = true)
        {
            await using var shop = new WebShop();
            var b = WebApplication.CreateBuilder();
            b.WebHost.UseTestServer();
            b.Services.AddSingleton(shop.Services.GetRequiredService<IVetoableAuthorizer>());
            if (agent) { if (model) b.Services.AddSingleton<IChatClient>(new StaffModel()); b.Services.AddVetoableAgent(); }
            b.Services.AddAuthentication("cookie").AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ShopCookie>("cookie", null);
            await using var app = b.Build();
            app.UseAuthentication();
            if (map is null) app.MapVetoable(); else map(app);
            await app.StartAsync();
            var http = app.GetTestClient();
            http.DefaultRequestHeaders.Add("Cookie", $"{ShopCookie.Name}=priya");
            var (status, meta, _) = await http.Send(HttpMethod.Get, "/vetoable/meta");
            Assert.Equal(200, status);
            return meta.GetProperty("features");
        }
        var with = await Features(agent: true);
        Assert.All(new[] { "changes", "records", "audit", "agents", "agentRuns", "chat", "events", "ask" }, f => Assert.True(with.GetProperty(f).GetBoolean(), f));
        var without = await Features(agent: false);
        Assert.False(without.GetProperty("ask").GetBoolean()); // no agent, no model: no questions (ADR 0023)
        Assert.False(without.GetProperty("agentRuns").GetBoolean());
        Assert.False(without.GetProperty("chat").GetBoolean());
        Assert.True(without.GetProperty("records").GetBoolean());

        // A host that maps its endpoints one by one and leaves the stream and the chat out: /meta never claims them.
        var some = await Features(agent: true, app => { app.MapVetoableChangeSets(); app.MapVetoableMeta(); });
        Assert.True(some.GetProperty("changes").GetBoolean());
        Assert.False(some.GetProperty("ask").GetBoolean());
        Assert.False(some.GetProperty("events").GetBoolean());
        Assert.False(some.GetProperty("chat").GetBoolean());

        // The agent registered but no model (the first-ten-minutes stumble): the chat is off and /meta says so, not a 500 on every message.
        var noModel = await Features(agent: true, model: false);
        Assert.False(noModel.GetProperty("chat").GetBoolean());
        Assert.False(noModel.GetProperty("ask").GetBoolean());
        Assert.True(noModel.GetProperty("changes").GetBoolean());
    }

    [Fact]
    public async Task A_sign_in_that_is_not_a_person_is_told_so_and_nobody_signed_in_is_told_to_sign_in()
    {
        await using var shop = new WebShop();
        var machine = (await shop.Http(shop.Token("svc", clientId: "ci")).Send(HttpMethod.Get, "/vetoable/changesets")).Body.GetProperty("detail").GetString()!;
        Assert.Contains("signed in, but not as a staff person", machine);
        Assert.Contains("amr", machine); // the claims a person's sign-in carries, so a test sign-in can add one
        var nobody = (await shop.Http(null).Send(HttpMethod.Get, "/vetoable/changesets")).Body.GetProperty("detail").GetString()!;
        Assert.Equal("Sign in as a person to use this.", nobody);
    }
}
