using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Vetoable.Mcp;

namespace Vetoable.Agent.Tests;

/// <summary>Sprint 5, T11.3 (ADR 0013): Microsoft Agent Framework style approval requests in front of a Vetoable proposal.</summary>
public class ApprovalBridgeTests
{
    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    private static (Shop Shop, IChatClient Client, ChatOptions Options) Make()
    {
        var shop = new Shop(autoApply: false, extra: s => s.AddVetoableAgent());
        var tools = shop.Services.GetRequiredService<VetoableToolset>().CreateTools(Jordan);
        var model = new ScriptedChat(
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }),
            _ => ScriptedChat.Say("Submitted for approval."));
        var client = new ChatClientBuilder(model).UseFunctionInvocation().Build();
        return (shop, client, new ChatOptions { Tools = ApprovalBridge.WithUserConfirmation(tools) });
    }

    private static int ChangeSets(Shop shop) => shop.Query(db => db.Set<ChangeSetRow>().Count());

    [Fact]
    public async Task The_person_in_the_chat_sees_a_preview_and_only_yes_makes_the_changeset()
    {
        var (shop, client, options) = Make();
        await using var _ = shop;
        var messages = new List<ChatMessage> { new(ChatRole.User, "Refund 5 for order 1048, it arrived damaged") };

        var first = await client.GetResponseAsync(messages, options);
        var request = first.Messages.SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>().Single();
        Assert.Equal(0, ChangeSets(shop)); // nothing proposed before the person says yes

        var preview = await ApprovalBridge.PreviewAsync(shop.Services, request, Jordan);
        Assert.Contains(preview.Changes, c => c.Entity == "Refund");
        Assert.Contains("Refund a customer for an order", preview.ToString());
        Assert.Equal(0, ChangeSets(shop)); // the preview stores nothing
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));

        messages.AddRange(first.Messages);
        messages.Add(new ChatMessage(ChatRole.User, [request.CreateResponse(true)]));
        var second = await client.GetResponseAsync(messages, options);
        Assert.Equal(1, ChangeSets(shop));
        var cs = shop.Query(db => db.Set<ChangeSetRow>().Single());
        Assert.Equal("Pending", cs.Status); // checkers still approve it in Vetoable
        Assert.Contains("Submitted", second.Text);
    }

    [Fact]
    public async Task No_makes_nothing()
    {
        var (shop, client, options) = Make();
        await using var _ = shop;
        var messages = new List<ChatMessage> { new(ChatRole.User, "Refund 5 for order 1048") };
        var first = await client.GetResponseAsync(messages, options);
        var request = first.Messages.SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>().Single();
        messages.AddRange(first.Messages);
        messages.Add(new ChatMessage(ChatRole.User, [request.CreateResponse(false, "not now")]));
        await client.GetResponseAsync(messages, options);
        Assert.Equal(0, ChangeSets(shop));
    }

    [Fact]
    public async Task Reads_are_never_wrapped_and_the_preview_keeps_the_proposers_rights()
    {
        var (shop, _, options) = Make();
        await using var _ = shop;
        Assert.All(options.Tools!.Where(t => VetoableToolset.ReadTools.Contains(t.Name)), t => Assert.IsNotType<ApprovalRequiredAIFunction>(t));
        Assert.IsType<ApprovalRequiredAIFunction>(options.Tools!.Single(t => t.Name == "refunds_issue"));

        shop.Auth.Revoked.Add("jordan"); // she lost her rights: the preview refuses like a proposal would
        var call = new FunctionCallContent("c1", "refunds_issue", new Dictionary<string, object?> { ["orderId"] = 1048, ["amount"] = 5m, ["reason"] = "x" });
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => ApprovalBridge.PreviewAsync(shop.Services, new ToolApprovalRequestContent("r1", call), Jordan));
    }
}

/// <summary>An action whose planned email names the row it creates (a "{{ref}}" until it is applied).</summary>
public sealed class ReceiptActions(ShopDb db, IVetoableOutbox outbox)
{
    [AgentAction("bridge.receipt", Description = "Refund with a receipt")]
    public async Task RefundWithReceipt(int orderId, CancellationToken ct)
    {
        var refund = new Refund { OrderId = orderId, Amount = 1m, Reason = "receipt" };
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("email", $"Receipt for refund {outbox.Ref(refund)}");
    }
}

public class ApprovalBridgePreviewTextTests
{
    [Fact]
    public async Task The_preview_reads_a_new_rows_placeholder_as_people_do_never_a_raw_ref()
    {
        await using var shop = new Shop(autoApply: false, extra: s => s.AddScoped<ReceiptActions>(), configureVetoable: v => v.AddActions<ReceiptActions>());
        var call = new FunctionCallContent("c1", "bridge_receipt", new Dictionary<string, object?> { ["orderId"] = 1048 });
        var preview = await ApprovalBridge.PreviewAsync(shop.Services, new ToolApprovalRequestContent("r1", call), Principal.Human("jordan"));
        Assert.Contains(preview.Effects, e => e.Contains("the new refund"));
        Assert.DoesNotContain("{{", preview.ToString());
    }
}
