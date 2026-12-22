using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Xunit.Abstractions;

namespace Vetoable.Agent.Tests;

// Sprint 2 recheck (after PR #44). "Holds_" = safe behaviour (red = hole), "Probe_" = measurement.
public class S2RecheckAgentTests(ITestOutputHelper output)
{
    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    [Fact]
    public async Task Holds_a_trigger_retried_after_a_model_failure_never_proposes_twice()
    {
        var proposed = new List<Guid>();
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "payment failed" }),
            _ => throw new HttpRequestException("503 from the model provider, after the proposal"),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "payment failed" }),
            _ => ScriptedChat.Say("proposed"));
        await using var shop = new Shop(autoApply: false, extra: s =>
        {
            s.AddSingleton<IChatClient>(chat);
            s.AddVetoableAgent(o => o.OnBackgroundStep = (_, step, _) => { if (step.ChangeSetId is { } id && step.Kind == AgentStepKind.Proposed) proposed.Add(id); return Task.CompletedTask; });
            s.AddVetoableAgentTrigger("payment_failed", _ => new AgentTriggerRun(Principal.Agent("agent:refunds"), "Payment for 1048 failed"));
        });
        var handler = shop.Services.GetServices<IVetoableEffectHandler>().Single(h => h.Kind == "trigger:payment_failed");
        var message = new OutboxMessage("app:t1", Guid.Empty, "trigger:payment_failed", "x", "{}");
        var first = await Record.ExceptionAsync(() => handler.HandleAsync(message, default)); // model fails after a proposal
        await handler.HandleAsync(message, default);                                          // the dispatcher's retry
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var pending = 0;
        foreach (var id in proposed) if ((await store.GetAsync(id, default))!.Status == ChangeSetStatus.Pending) pending++;
        output.WriteLine($"first threw {first?.GetType().Name ?? "no"}; proposals {proposed.Count}, pending {pending}");
        Assert.True(pending <= 1, $"one domain event, {pending} identical pending refunds");
    }

    [Fact]
    public async Task Holds_a_proposal_whose_reader_stopped_at_the_tool_result_is_linked()
    {
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "x" }),
            _ => ScriptedChat.Say("proposed"));
        await using var shop = new Shop(autoApply: false, extra: s => { s.AddSingleton<IChatClient>(chat); s.AddVetoableAgent(); });
        var agentChat = shop.Services.GetRequiredService<AgentChat>();
        Guid? id = null;
        await foreach (var s in agentChat.SendAsync("c1", Jordan, "refund"))
            if (s is { Kind: AgentStepKind.ToolResult, Tool: "refunds_issue" })
            {
                id = JsonDocument.Parse(s.Json!).RootElement.GetProperty("changeSetId").GetGuid();
                break; // the UI's connection dropped right after the tool result, before "Proposed"
            }
        var owner = await shop.Services.GetRequiredService<IAgentConversationStore>().FindByChangeSetAsync(id!.Value, default);
        output.WriteLine($"conversation of {id}: {owner ?? "none"}");
        Assert.NotNull(owner);
    }
}
