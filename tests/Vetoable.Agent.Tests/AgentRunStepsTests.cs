using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Agent.Tests;

/// <summary>ADR 0016 §6: the steps of a stored run are exactly what the live run showed and what its tools gave the agent.</summary>
public class AgentRunStepsTests
{
    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    [Fact]
    public async Task A_stored_run_reads_back_as_the_steps_the_live_run_yielded()
    {
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("get", new { entity = "Order", key = "1048" }),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }),
            _ => ScriptedChat.Say("Submitted for approval."));
        await using var shop = new Shop(autoApply: false, extra: s => { s.AddSingleton<IChatClient>(chat); s.AddVetoableAgent(); });
        var live = new List<AgentStep>();
        var before = DateTimeOffset.UtcNow;
        await foreach (var step in shop.Services.GetRequiredService<AgentChat>().SendAsync("chat:jordan", Jordan, "Refund 5 on 1048")) live.Add(step);

        var run = (await shop.Services.GetRequiredService<IAgentConversationStore>().GetAsync("chat:jordan", default))!;
        var steps = AgentRunSteps.Of(run);
        // Every tool result the live run showed is, byte for byte, the result step of the stored run.
        Assert.Equal(live.Where(s => s.Kind == AgentStepKind.ToolResult).Select(s => (s.Tool, s.Json)),
            steps.Where(s => s.Kind is AgentRunStep.ResultKind or AgentRunStep.Refused).Select(s => (s.Name, s.Result)));
        Assert.Equal(live.Where(s => s.Kind == AgentStepKind.Proposed).Select(s => s.ChangeSetId), steps.Where(s => s.Kind == AgentRunStep.Proposed).Select(s => s.ChangeSetId));
        Assert.Equal(["message", "call", "result", "call", "result", "proposed", "message"], steps.Select(s => s.Kind));
        Assert.Equal((AgentRunKinds.Chat, true, true), (run.Kind, run.CreatedAtUtc >= before, run.UpdatedAtUtc >= run.CreatedAtUtc));
    }

    [Fact]
    public void A_notification_the_chat_added_is_a_notice_not_the_persons_words()
    {
        var marked = new ChatMessage(ChatRole.User, "The change 3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11 is now Applied") { AdditionalProperties = new AdditionalPropertiesDictionary { ["vetoable.notice"] = "3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11 Applied" } };
        var c = new AgentConversation { Id = "x", Principal = Jordan, Messages = [marked] };
        Assert.Equal(AgentRunStep.Notice, Assert.Single(AgentRunSteps.Of(c)).Kind);
    }
}
