using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.Agent;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §8 (design §19): the staff chat - the server fixes audience and agent, sends run once, parts are typed.</summary>
public class ChatTests
{
    private const string C = "/vetoable/agents/chat/conversations";

    private static async Task<string> Start(WebShop shop, string who = "jordan")
    {
        var (status, body, _) = await shop.Http(shop.Token(who)).Send(HttpMethod.Post, C);
        Assert.Equal(201, status);
        return body.GetProperty("id").GetString()!;
    }

    private static Task<(int Status, JsonElement Body, string? ETag)> Say(WebShop shop, string id, string cid, string text, string who = "jordan") =>
        shop.Http(shop.Token(who)).Send(HttpMethod.Post, $"{C}/{id}/messages", new { clientMessageId = cid, text });

    private static List<string> Kinds(JsonElement turn) =>
        turn.GetProperty("messages").EnumerateArray().SelectMany(m => m.GetProperty("parts").EnumerateArray()).Select(p => p.GetProperty("kind").GetString()!).ToList();

    [Fact]
    public async Task The_server_chooses_audience_and_agent_and_the_id_is_not_guessable()
    {
        await using var shop = new WebShop();
        var (_, conversation, _) = await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, C, new { audience = "customer", agent = "agent:other" }); // ignored
        Assert.Equal(("staff", "agent:refunds"), (conversation.GetProperty("audience").GetString(), conversation.GetProperty("agent").GetString()));
        var id = conversation.GetProperty("id").GetString()!;
        Assert.StartsWith("c_", id);
        Assert.True(id.Length >= 22);
        Assert.NotEqual(id, await Start(shop));
    }

    [Fact]
    public async Task A_message_runs_the_agent_and_answers_typed_parts_a_repeat_runs_nothing()
    {
        await using var shop = new WebShop();
        var id = await Start(shop);
        var (status, turn, _) = await Say(shop, id, "m1", "refund 5 on 1048");
        Assert.Equal(200, status);
        Assert.Equal(["text", "step", "step", "change-ref", "text"], Kinds(turn));
        var first = turn.GetProperty("messages")[0];
        Assert.Equal(("me", "m1"), (first.GetProperty("role").GetString(), first.GetProperty("clientMessageId").GetString()));
        var changeSet = turn.GetProperty("messages").EnumerateArray().SelectMany(m => m.GetProperty("parts").EnumerateArray())
            .Single(p => p.GetProperty("kind").GetString() == "change-ref").GetProperty("changeSetId").GetGuid();
        Assert.Equal("Pending", (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, $"/vetoable/changesets/{changeSet}")).Body.GetProperty("status").GetString());
        Assert.DoesNotContain("Customer", turn.GetRawText()); // a step says its tool's name, never what the tool read

        var calls = shop.Model.Calls;
        var (_, again, _) = await Say(shop, id, "m1", "refund 5 on 1048");
        Assert.Equal(turn.GetRawText(), again.GetRawText()); // the same answer
        Assert.Equal(calls, shop.Model.Calls); // and nothing ran
        Assert.Equal(1, shop.Query(db => db.Set<Vetoable.EntityFrameworkCore.ChangeSetRow>().Count()));

        var (_, second, _) = await Say(shop, id, "m2", "thanks");
        Assert.Equal(["text", "text"], Kinds(second));
        var (_, page, _) = await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, $"{C}/{id}/messages?limit=3");
        var (_, rest, _) = await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, $"{C}/{id}/messages?limit=3&cursor={page.GetProperty("next").GetString()}");
        Assert.Equal(["m2"], rest.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("clientMessageId").GetString()).OfType<string>());
    }

    [Fact]
    public async Task The_same_send_twice_at_once_runs_once()
    {
        await using var shop = new WebShop();
        shop.Model.Delay = TimeSpan.FromMilliseconds(150);
        var id = await Start(shop);
        var both = await Task.WhenAll(Say(shop, id, "same", "hello"), Say(shop, id, "same", "hello"));
        Assert.All(both, r => Assert.Equal(200, r.Status));
        Assert.Equal(both[0].Body.GetRawText(), both[1].Body.GetRawText());
        var messages = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, $"{C}/{id}/messages")).Body.GetProperty("items");
        Assert.Single(messages.EnumerateArray(), m => m.GetProperty("role").GetString() == "me");
    }

    [Fact]
    public async Task Someone_elses_conversation_is_404_and_an_agent_or_a_customer_cannot_chat_here()
    {
        await using var shop = new WebShop();
        var id = await Start(shop);
        Assert.Equal(404, (await Say(shop, id, "x", "hi", "priya")).Status);
        Assert.Equal(404, (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"{C}/{id}/messages")).Status);
        Assert.Equal(404, (await Say(shop, "c_guess", "x", "hi")).Status);
        Assert.Equal(401, (await shop.Http(shop.Token("jordan", actor: "agent:refunds")).Send(HttpMethod.Post, C)).Status);
        Assert.Equal(400, (await Say(shop, id, new string('x', 101), "hi")).Status);
        Assert.Equal(400, (await Say(shop, id, "y", new string('x', 4001))).Status);
        Assert.Equal(400, (await Say(shop, id, "z", "")).Status);
    }

    [Fact]
    public async Task A_limiter_that_says_no_is_429_rate_limited_and_nothing_runs()
    {
        await using var shop = new WebShop(b => b.Services.Replace(ServiceDescriptor.Singleton<IVetoableChatLimiter>(new NoMore())));
        var id = await Start(shop);
        var (status, problem, _) = await Say(shop, id, "m1", "hi");
        Assert.Equal((429, "rate-limited"), (status, problem.GetProperty("code").GetString()));
        Assert.Equal(0, shop.Model.Calls);
    }

    private sealed class NoMore : IVetoableChatLimiter
    {
        public ValueTask<bool> AllowAsync(Principal person, string conversationId, string audience, CancellationToken ct) => ValueTask.FromResult(false);
    }

    [Fact]
    public async Task Without_a_profile_for_the_staff_agent_the_chat_is_unavailable()
    {
        await using var shop = new WebShop(b => b.Services.Replace(ServiceDescriptor.Singleton(new AgentChatOptions { StaffAgentId = "agent:nobody" })));
        Assert.Equal(503, (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, C)).Status);
    }
}
