using System.Text.Json;
using Vetoable.Agent;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §22: GET /vetoable/agents/chat/conversations - my conversations, newest first, never anyone else's.</summary>
public class ConversationListTests
{
    private const string C = "/vetoable/agents/chat/conversations";
    private static readonly Principal Agent = Principal.Agent("agent:refunds");

    private static WebShop Shop() => new(b => b.Configuration["Vetoable:AgentOperators"] = "priya");

    private static string?[] Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetString()).ToArray();

    [Fact]
    public async Task A_person_lists_only_their_own_conversations_newest_first()
    {
        await using var shop = Shop();
        var t = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        await AgentRunTests.Seed(shop, "chat:old", Principal.Human("jordan").Via(Agent), Guid.NewGuid(), t);
        await AgentRunTests.Seed(shop, "chat:new", Principal.Human("jordan").Via(Agent), Guid.NewGuid(), t.AddHours(1));
        await AgentRunTests.Seed(shop, "chat:priya", Principal.Human("priya").Via(Agent), Guid.NewGuid(), t.AddHours(2));
        await AgentRunTests.Seed(shop, "trigger:jordan", Principal.Human("jordan").Via(Agent), Guid.NewGuid(), t.AddHours(3), AgentRunKinds.Trigger);
        await AgentRunTests.Seed(shop, "trigger:alone", Agent, Guid.NewGuid(), t.AddHours(4), AgentRunKinds.Trigger);

        var (status, jordan, _) = await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, C);
        Assert.Equal(200, status);
        Assert.Equal(["chat:new", "chat:old"], Ids(jordan)); // a trigger is not a conversation the person had
        var first = jordan.GetProperty("items")[0];
        Assert.Equal("Refund 20 on order 1048, it arrived broken", first.GetProperty("title").GetString());
        Assert.Equal(t.AddHours(1).AddSeconds(5), first.GetProperty("updatedAtUtc").GetDateTimeOffset());
        // An agent operator sees every run in /agents/runs, but here only their own conversations.
        Assert.Equal(["chat:priya"], Ids((await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, C)).Body));
        Assert.Empty(Ids((await shop.Http(shop.Token("marcus")).Send(HttpMethod.Get, C)).Body));
    }

    [Fact]
    public async Task Pages_follow_the_cursor_and_strangers_are_refused()
    {
        await using var shop = Shop();
        var t = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 3; i++) await AgentRunTests.Seed(shop, $"chat:{i}", Principal.Human("jordan").Via(Agent), Guid.NewGuid(), t.AddMinutes(i));
        var http = shop.Http(shop.Token("jordan"));
        var one = (await http.Send(HttpMethod.Get, $"{C}?limit=2")).Body;
        Assert.Equal(["chat:2", "chat:1"], Ids(one));
        var two = (await http.Send(HttpMethod.Get, $"{C}?limit=2&cursor={one.GetProperty("next").GetString()}")).Body;
        Assert.Equal(["chat:0"], Ids(two));
        Assert.Equal(JsonValueKind.Null, two.GetProperty("next").ValueKind);
        Assert.Equal(400, (await http.Send(HttpMethod.Get, $"{C}?cursor=nope")).Status);
        Assert.Equal(401, (await shop.Http(null).Send(HttpMethod.Get, C)).Status);
        Assert.Equal(401, (await shop.Http(shop.Token("jordan", customer: true)).Send(HttpMethod.Get, C)).Status); // a customer is not staff
        Assert.Equal(401, (await shop.Http(shop.Token("jordan", actor: "agent:refunds")).Send(HttpMethod.Get, C)).Status); // nor an agent for them
    }

    [Fact]
    public async Task A_long_first_message_is_shortened()
    {
        await using var shop = Shop();
        var c = await AgentRunTests.Seed(shop, "chat:long", Principal.Human("jordan").Via(Agent), Guid.NewGuid());
        var store = shop.Services.GetService(typeof(IAgentConversationStore)) as IAgentConversationStore;
        c.Messages[0] = new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, new string('x', 200));
        Assert.True(await store!.TrySaveAsync(c, c.Version, default));
        var title = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, C)).Body.GetProperty("items")[0].GetProperty("title").GetString()!;
        Assert.Equal(ChatEndpoints.TitleLength, title.Length);
        Assert.EndsWith("…", title);
    }

    [Fact]
    public async Task Newer_trigger_runs_never_make_a_page_short()
    {
        await using var shop = Shop();
        var t = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 3; i++) await AgentRunTests.Seed(shop, $"chat:{i}", Principal.Human("jordan").Via(Agent), Guid.NewGuid(), t.AddMinutes(i));
        for (var i = 0; i < 3; i++) await AgentRunTests.Seed(shop, $"trigger:{i}", Principal.Human("jordan").Via(Agent), Guid.NewGuid(), t.AddHours(1 + i), AgentRunKinds.Trigger);
        var page = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, $"{C}?limit=2")).Body;
        Assert.Equal(["chat:2", "chat:1"], Ids(page));
        Assert.Equal(JsonValueKind.String, page.GetProperty("next").ValueKind);
    }
}
