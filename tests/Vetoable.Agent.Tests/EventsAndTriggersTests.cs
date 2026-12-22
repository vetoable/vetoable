using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Agent.Tests;

public sealed class ClashActions
{
    [AgentAction("describe.model")]
    public Task Describe(CancellationToken ct) => Task.CompletedTask;
}

public sealed class Mailbox : IVetoableEffectHandler
{
    public string Kind => "email";
    public Task HandleAsync(OutboxMessage message, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>T5.6 and T5.7, ADR 0008 §3-4: the agent continues on ChangeSet events, and domain events start agent runs.</summary>
public class EventsAndTriggersTests
{
    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    private sealed class World : IAsyncDisposable
    {
        public required Shop Shop;
        public required ScriptedChat Chat;
        public List<(string Conversation, AgentStep Step)> Background { get; } = new();
        public ChangeSetService Vetoable => Shop.Vetoable;
        public AgentChat AgentChat => Shop.Services.GetRequiredService<AgentChat>();
        public IAgentConversationStore Conversations => Shop.Services.GetRequiredService<IAgentConversationStore>();
        public async Task DispatchAll() { while (await Shop.Services.GetRequiredService<VetoableDispatcher<ShopDb>>().DispatchOnceAsync(default) > 0) { } }
        public ValueTask DisposeAsync() => Shop.DisposeAsync();
    }

    private static World Make(ScriptedChat chat, Action<IServiceCollection>? more = null, Action<VetoableBuilder>? configure = null)
    {
        World? world = null;
        var shop = new Shop(autoApply: false, extra: s =>
        {
            s.AddSingleton<IChatClient>(chat);
            s.AddSingleton<IVetoableEffectHandler, Mailbox>();
            s.AddVetoableBackground<ShopDb>();
            s.AddVetoableAgent(o => o.OnBackgroundStep = (c, step, _) => { world!.Background.Add((c, step)); return Task.CompletedTask; });
            more?.Invoke(s);
        }, configureVetoable: configure);
        world = new World { Shop = shop, Chat = chat };
        return world;
    }

    private static string Last(IList<ChatMessage> messages) => messages[^1].Text;

    private static async Task<List<AgentStep>> Send(World w, string conversation, string text)
    {
        var steps = new List<AgentStep>();
        await foreach (var s in w.AgentChat.SendAsync(conversation, Jordan, text)) steps.Add(s);
        return steps;
    }

    private static ScriptedChat RefundThenReport() => new(
        _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }),
        _ => ScriptedChat.Say("Proposed; waiting for approval."),
        m => ScriptedChat.Say("Heard: " + Last(m)));

    [Fact]
    public async Task The_agent_continues_its_conversation_once_when_its_change_is_applied()
    {
        await using var w = Make(RefundThenReport());
        var steps = await Send(w, "c1", "Refund 5 for order 1048");
        var id = steps.Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId!.Value;
        await w.DispatchAll(); // "proposed": the run that proposed already knows
        Assert.Equal(2, w.Chat.Calls.Count);

        await w.Vetoable.ApproveAsync(id, Principal.Human("priya"));
        await w.Vetoable.ApproveAsync(id, Principal.Human("marcus"));
        await w.DispatchAll(); // approvals: for people's streams, not the agent
        Assert.Equal(2, w.Chat.Calls.Count);

        await w.Vetoable.ApplyAsync(id, Principal.Human("marcus"));
        await w.DispatchAll();
        Assert.Equal(3, w.Chat.Calls.Count);
        var notification = Last(w.Chat.Calls[2]);
        Assert.Contains("not a message from the user", notification);
        Assert.Contains("Applied", notification);
        Assert.DoesNotContain("Sam", notification); // AgentView: the customer's name is sensitive
        Assert.Contains(w.Background, b => b.Conversation == "c1" && b.Step.Kind == AgentStepKind.Finished);

        // At least once: the same event delivered again is skipped.
        var events = await w.Shop.Services.GetRequiredService<IChangeSetStore>().GetEventsAsync(id, 0, default);
        var applied = events.Single(e => e.Type == "vetoable.changeset.applied");
        await w.Shop.Services.GetRequiredService<AgentResumer>().HandleAsync(new OutboxMessage(applied.Id, id, OutboxRow.EventKind, applied.Type, applied.ToCloudEvent()), default);
        Assert.Equal(3, w.Chat.Calls.Count);
        var saved = await w.Conversations.GetAsync("c1", default);
        Assert.Contains(applied.Id, saved!.Handled);
        Assert.Contains(id, saved.Proposed);
    }

    [Fact]
    public async Task A_rejection_reaches_the_agent_without_the_reason_a_person_wrote()
    {
        // Decision of 09.12.2026 (A4): an approver's free text may name data the agent may not read; agents get only "rejected".
        await using var w = Make(RefundThenReport());
        var steps = await Send(w, "c1", "Refund 5 for order 1048");
        var id = steps.Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId!.Value;
        await w.Vetoable.RejectAsync(id, Principal.Human("priya"), "Customer Sam Petrova owes us money");
        await w.DispatchAll();
        var notification = Last(w.Chat.Calls[^1]);
        Assert.Contains("Rejected", notification);
        Assert.Contains("A person rejected it", notification);
        Assert.DoesNotContain("Petrova", notification);
    }

    [Fact]
    public async Task A_host_may_show_reject_reasons_to_agents()
    {
        await using var w = Make(RefundThenReport(), configure: v => v.Options = v.Options with { ShowRejectReasonsToAgents = true });
        var steps = await Send(w, "c1", "Refund 5 for order 1048");
        var id = steps.Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId!.Value;
        await w.Vetoable.RejectAsync(id, Principal.Human("priya"), "Too much: at most 3 without a photo");
        await w.DispatchAll();
        Assert.Contains("at most 3", Last(w.Chat.Calls[^1]));
    }

    [Fact]
    public async Task An_action_whose_tool_name_is_taken_is_named_in_the_error()
    {
        await using var shop = new Shop(extra: s => s.AddScoped<ClashActions>().AddSingleton<IChatClient>(new ScriptedChat(_ => ScriptedChat.Say("x"))).AddVetoableAgent(),
            configureVetoable: v => { v.AddActions<ClashActions>(); v.AddAgentProfile("agent:clash", ["describe.model"], ["Order"]); });
        var ex = Assert.Throws<InvalidOperationException>(() =>
            shop.Services.GetRequiredService<Vetoable.Mcp.VetoableToolset>().CreateTools(Principal.Agent("agent:clash")));
        Assert.Contains("describe_model", ex.Message);
    }

    [Fact]
    public async Task Changes_not_proposed_by_a_conversation_wake_nobody()
    {
        await using var w = Make(RefundThenReport());
        var cs = await w.Vetoable.ProposeAsync(w.Shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "x" }), Principal.Human("jordan"), InitiatorKind.Human);
        await w.Vetoable.RejectAsync(cs.Id, Principal.Human("priya"), "no");
        await w.DispatchAll();
        Assert.Empty(w.Chat.Calls);
    }

    [Fact]
    public async Task A_user_cannot_write_into_someone_elses_conversation()
    {
        await using var w = Make(RefundThenReport());
        await Send(w, "c1", "Refund 5 for order 1048");
        await Assert.ThrowsAsync<VetoableForbiddenException>(async () =>
        {
            await foreach (var _ in w.AgentChat.SendAsync("c1", Principal.Human("bob").Via(Principal.Agent("agent:refunds")), "hi")) { }
        });
    }

    [Fact]
    public async Task Two_runs_on_one_conversation_one_save_wins_nothing_is_lost_silently()
    {
        var chat = new ScriptedChat(m => ScriptedChat.Say("ok: " + Last(m))) { Delay = TimeSpan.FromMilliseconds(400) };
        await using var w = Make(chat);
        await Send(w, "c1", "first"); // the conversation exists (version 1)
        var slow = Send(w, "c1", "slow message");
        await Task.Delay(100);
        chat.Delay = TimeSpan.Zero;
        await Send(w, "c1", "fast message"); // saves version 2 while the slow run still waits for the model
        await Assert.ThrowsAsync<VetoableException>(() => slow);
        var saved = await w.Conversations.GetAsync("c1", default);
        Assert.Contains(saved!.Messages, m => m.Text == "fast message");
        Assert.DoesNotContain(saved.Messages, m => m.Text == "slow message"); // the loser is reported, never merged unseen
    }

    [Fact]
    public async Task A_change_taken_back_by_people_wakes_the_agent()
    {
        var mcp = Principal.Human("jordan").Via(Principal.Agent("agent:mcp"));
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("vetoable_update_fields", new { entity = "Order", key = "1048", fields = new { Status = "Lost" } }),
            _ => ScriptedChat.Say("Proposed."),
            m => ScriptedChat.Say("Heard: " + Last(m)));
        await using var w = Make(chat);
        var steps = new List<AgentStep>();
        await foreach (var s in w.AgentChat.SendAsync("c1", mcp, "mark 1048 lost")) steps.Add(s);
        var id = steps.Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId!.Value;
        var done = await w.Vetoable.ApproveAsync(id, Principal.Human("priya"));
        if (done.Status == ChangeSetStatus.Pending) done = await w.Vetoable.ApproveAsync(id, Principal.Human("marcus"));
        await w.Vetoable.ApplyAsync(id, Principal.Human("marcus"));
        await w.DispatchAll();
        var calls = w.Chat.Calls.Count;
        var revert = await w.Vetoable.ProposeRevertAsync(id, Principal.Human("priya"));
        var r = await w.Vetoable.ApproveAsync(revert.Id, Principal.Human("marcus"));
        if (r.Status == ChangeSetStatus.Pending) r = await w.Vetoable.ApproveAsync(revert.Id, Principal.Human("sam"));
        if (r.Status == ChangeSetStatus.Approved) await w.Vetoable.ApplyAsync(revert.Id, Principal.Human("marcus"));
        await w.DispatchAll();
        Assert.Equal(calls + 1, w.Chat.Calls.Count); // sprint 3 retro S3-10
        Assert.Contains("Reverted", Last(w.Chat.Calls[^1]));
    }

    // ---------- T5.7 triggers ----------

    private static void PaymentFailed(IServiceCollection s) =>
        s.AddVetoableAgentTrigger("payment_failed", payload => new AgentTriggerRun(Principal.Agent("agent:refunds"),
            $"Payment for order {payload.GetProperty("orderId").GetInt32()} failed. If it was charged, propose a refund of {payload.GetProperty("amount").GetDecimal()}."));

    [Fact]
    public async Task A_domain_event_in_the_apps_transaction_starts_one_agent_run_that_proposes()
    {
        var chat = new ScriptedChat(
            m => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 7m, reason = Last(m)[..20] }),
            _ => ScriptedChat.Say("Proposed a refund."));
        await using var w = Make(chat, PaymentFailed);

        // The app's own code path (no run): the trigger is written with the app's change, or not at all.
        using (var scope = w.Shop.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            db.Orders.Single(o => o.Id == 1048).Status = "PaymentFailed";
            scope.ServiceProvider.GetRequiredService<IVetoableOutbox>()
                .Enqueue("trigger:payment_failed", "Payment failed for 1048", JsonSerializer.Serialize(new { orderId = 1048, amount = 7m }));
            await db.SaveChangesAsync();
        }
        await w.DispatchAll();

        Assert.Equal(2, chat.Calls.Count);
        Assert.Contains("Payment for order 1048 failed", Last(chat.Calls[0]));
        var proposed = w.Background.Single(b => b.Step.Kind == AgentStepKind.Proposed);
        var cs = await w.Shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(proposed.Step.ChangeSetId!.Value, default);
        Assert.Equal(InitiatorKind.Event, cs!.Initiator);
        Assert.Equal(ChangeSetStatus.Pending, cs.Status);
        Assert.Equal("agent:refunds", cs.Author.Id);

        // Delivered again (at least once): the run is not repeated.
        var row = w.Shop.Query(db => db.Set<OutboxRow>().Single(o => o.Kind == "trigger:payment_failed"));
        var handler = w.Shop.Services.GetServices<IVetoableEffectHandler>().Single(h => h.Kind == "trigger:payment_failed");
        await handler.HandleAsync(new OutboxMessage(row.Id, row.ChangeSetId, row.Kind, row.Description, row.PayloadJson), default);
        Assert.Equal(2, chat.Calls.Count);
    }

    [Fact]
    public async Task A_trigger_of_a_rolled_back_change_never_runs()
    {
        var chat = new ScriptedChat(_ => ScriptedChat.Say("should not run"));
        await using var w = Make(chat, PaymentFailed);
        using (var scope = w.Shop.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IVetoableOutbox>()
                .Enqueue("trigger:payment_failed", "x", JsonSerializer.Serialize(new { orderId = 1048, amount = 7m }));
            // no SaveChanges: the app's change did not commit
        }
        await w.DispatchAll();
        Assert.Empty(chat.Calls);
    }

    [Fact]
    public async Task A_trigger_must_run_as_an_agent()
    {
        var chat = new ScriptedChat(_ => ScriptedChat.Say("x"));
        await using var w = Make(chat, s => s.AddVetoableAgentTrigger("bad", _ => new AgentTriggerRun(Principal.Human("jordan"), "go")));
        var handler = w.Shop.Services.GetServices<IVetoableEffectHandler>().Single(h => h.Kind == "trigger:bad");
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(new OutboxMessage("app:1", Guid.Empty, "trigger:bad", "x", "{}"), default));
        Assert.Empty(chat.Calls);
    }
}
