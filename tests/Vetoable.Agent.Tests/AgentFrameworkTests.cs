using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Vetoable.Mcp;

namespace Vetoable.Agent.Tests;

/// <summary>
/// ADR 0013 / 0019 §5: the approval bridge inside the real Microsoft Agent Framework (Microsoft.Agents.AI 1.29, referenced by
/// this test project only - the libraries depend on Microsoft.Extensions.AI alone). A ChatClientAgent with a session asks the
/// person first; only "yes" makes the ChangeSet, which then waits for checkers in Vetoable.
/// </summary>
public class AgentFrameworkTests
{
    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    private static (Shop Shop, AIAgent Agent) Make()
    {
        var shop = new Shop(autoApply: false, extra: s => s.AddVetoableAgent());
        var tools = shop.Services.GetRequiredService<VetoableToolset>().CreateTools(Jordan);
        var model = new ScriptedChat(
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }),
            _ => ScriptedChat.Say("Submitted for approval."));
        var agent = new ChatClientAgent(model, new ChatClientAgentOptions
        {
            Name = "refunds",
            ChatOptions = new ChatOptions { Instructions = "Help with refunds.", Tools = ApprovalBridge.WithUserConfirmation(tools) },
        });
        return (shop, agent);
    }

    private static int ChangeSets(Shop shop) => shop.Query(db => db.Set<ChangeSetRow>().Count());

    private static ToolApprovalRequestContent Request(AgentResponse r) =>
        r.Messages.SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>().Single();

    [Fact]
    public async Task The_framework_asks_first_the_preview_stores_nothing_and_yes_makes_one_pending_changeset()
    {
        var (shop, agent) = Make();
        await using var _ = shop;
        var session = await agent.CreateSessionAsync();

        var first = await agent.RunAsync("Refund 5 for order 1048, it arrived damaged", session);
        var request = Request(first);
        Assert.Equal("refunds_issue", ((FunctionCallContent)request.ToolCall).Name);
        Assert.Equal(0, ChangeSets(shop));

        var preview = await ApprovalBridge.PreviewAsync(shop.Services, request, Jordan);
        Assert.Contains(preview.Changes, c => c.Entity == "Refund");
        Assert.Equal(0, ChangeSets(shop));

        var second = await agent.RunAsync(new ChatMessage(ChatRole.User, [request.CreateResponse(true)]), session);
        Assert.Contains("Submitted", second.Text);
        var cs = shop.Query(db => db.Set<ChangeSetRow>().Single());
        Assert.Equal("Pending", cs.Status);
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded)); // nothing applied before checkers approve
    }

    [Fact]
    public async Task In_the_framework_no_makes_nothing()
    {
        var (shop, agent) = Make();
        await using var _ = shop;
        var session = await agent.CreateSessionAsync();
        var request = Request(await agent.RunAsync("Refund 5 for order 1048", session));
        await agent.RunAsync(new ChatMessage(ChatRole.User, [request.CreateResponse(false, "not now")]), session);
        Assert.Equal(0, ChangeSets(shop));
    }

    [Fact]
    public void The_libraries_do_not_reference_the_framework()
    {
        foreach (var asm in new[] { typeof(ApprovalBridge).Assembly, typeof(VetoableToolset).Assembly, typeof(ActionRegistry).Assembly, typeof(VetoableBuilder).Assembly })
            Assert.DoesNotContain(asm.GetReferencedAssemblies(), r => r.Name!.StartsWith("Microsoft.Agents", StringComparison.Ordinal));
    }
}
