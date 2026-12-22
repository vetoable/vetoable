using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;

namespace Vetoable.AspNetCore.Tests;

/// <summary>A refused call's words (the host's message) go through the value safety net in the chat (ADR 0016 §14).</summary>
public class ChatRefusalTests
{
    private static async Task<string> RefusedText(WebShop shop, string error, Dictionary<string, object?> args)
    {
        var c = new AgentConversation
        {
            Id = "chat:refused", Principal = Principal.Human("jordan").Via(Principal.Agent("agent:refunds")), CreatedAtUtc = DateTimeOffset.UtcNow,
            Messages =
            [
                new ChatMessage(ChatRole.User, "refund order 1048"),
                new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "refunds_issue", args)]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", JsonSerializer.SerializeToElement(new { error }))]),
                new ChatMessage(ChatRole.Assistant, "I could not."),
            ],
        };
        Assert.True(await shop.Services.GetRequiredService<IAgentConversationStore>().TrySaveAsync(c, 0, default));
        var page = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, "/vetoable/agents/chat/conversations/chat:refused/messages")).Body;
        return page.GetProperty("items").EnumerateArray().SelectMany(m => m.GetProperty("parts").EnumerateArray())
            .Single(p => p.GetProperty("kind").GetString() == "refused").GetProperty("text").GetString()!;
    }

    [Fact]
    public async Task A_sensitive_value_of_the_record_the_call_named_is_masked()
    {
        await using var shop = new WebShop();
        Assert.Equal("Order 1048 of *** is on hold.", await RefusedText(shop, "Order 1048 of Sam is on hold.", new() { ["orderId"] = 1048, ["amount"] = 5 }));
    }

    [Fact]
    public async Task An_entity_and_key_pair_names_the_record_too_and_plain_words_stay()
    {
        await using var shop = new WebShop();
        Assert.Equal("*** may not be read.", await RefusedText(shop, "Sam may not be read.", new() { ["entity"] = "Order", ["key"] = "1048" }));
        await using var other = new WebShop();
        Assert.Equal("Refund 900 exceeds what was paid.", await RefusedText(other, "Refund 900 exceeds what was paid.", new() { ["orderId"] = 1048 }));
    }
}
