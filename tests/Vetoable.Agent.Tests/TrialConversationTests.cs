using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Agent.Tests;

/// <summary>ADR 0026 point 5: a trial suggestion and a real one are never twins; a trial conversation stays trial through every run and resume.</summary>
public class TrialConversationTests
{
    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    private static (Shop Shop, VetoableAgent Agent) Agent(ScriptedChat chat)
    {
        var shop = new Shop(autoApply: false, extra: s => s.AddSingleton<IChatClient>(chat).AddVetoableAgent());
        return (shop, shop.Services.GetRequiredService<VetoableAgent>());
    }

    private static async Task<(Guid Id, bool Merged)> Propose(VetoableAgent agent, bool trial)
    {
        var steps = new List<AgentStep>();
        await foreach (var s in agent.RunAsync(new AgentRunRequest(Jordan, [new ChatMessage(ChatRole.User, "refund 5 on 1048")]) { IsTrial = trial })) steps.Add(s);
        return (steps.Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId!.Value, steps.Any(s => s.Kind == AgentStepKind.ToolResult && s.Json!.Contains("\"merged\":true")));
    }

    private static ScriptedChat Refunds() => new(_ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }), _ => ScriptedChat.Say("Proposed."));

    [Fact]
    public async Task A_real_proposal_identical_to_a_waiting_trial_one_is_a_new_card_and_the_other_way_round_but_two_of_a_kind_still_merge()
    {
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }), _ => ScriptedChat.Say("a"),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }), _ => ScriptedChat.Say("b"),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }), _ => ScriptedChat.Say("c"),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }), _ => ScriptedChat.Say("d"));
        var (shop, agent) = Agent(chat);
        await using var _ = shop;
        var (trial, m1) = await Propose(agent, trial: true);
        var (real, m2) = await Propose(agent, trial: false);
        Assert.False(m1 || m2);
        Assert.NotEqual(trial, real); // the real one is not "already waiting": that card is never applied
        var (again, m3) = await Propose(agent, trial: false);
        Assert.True(m3);
        Assert.Equal(real, again); // two real ones are twins, as before
        var (trialAgain, m4) = await Propose(agent, trial: true);
        Assert.True(m4);
        Assert.Equal(trial, trialAgain);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        Assert.True((await store.GetAsync(trial, default))!.IsTrial);
        Assert.False((await store.GetAsync(real, default))!.IsTrial);
    }

    private static (Shop Shop, AgentChat Chat, ScriptedChat Model) World(params Func<IList<ChatMessage>, ChatResponse>[] script)
    {
        var model = new ScriptedChat(script);
        var shop = new Shop(autoApply: false, extra: s => { s.AddSingleton<IChatClient>(model); s.AddVetoableBackground<ShopDb>(); s.AddVetoableAgent(); },
            configureVetoable: v => v.AddAgentProfile("agent:assistant", ["refunds.issue"], ["Order", "Refund"]));
        return (shop, shop.Services.GetRequiredService<AgentChat>(), model);
    }

    [Fact]
    public async Task Everything_proposed_in_a_trial_conversation_is_trial_also_after_a_resume_and_the_mark_never_changes()
    {
        var (shop, chat, _) = World(
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "first" }), _ => ScriptedChat.Say("Proposed."),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 7m, reason = "after the rejection" }), _ => ScriptedChat.Say("Proposed again."));
        await using var _ = shop;
        var person = Principal.Human("jordan");
        var profiles = shop.Services.GetRequiredService<AgentProfiles>();
        var real = await chat.StartAsync(person, ChatAudiences.Staff, profiles, default);
        var trial = await chat.StartAsync(person, ChatAudiences.Staff, profiles, default, trial: true);
        Assert.False(real.IsTrial);
        Assert.True(trial.IsTrial);

        var first = new List<AgentStep>();
        await foreach (var s in chat.SendAsync(trial.Id, trial.Principal, "refund 5 on 1048")) first.Add(s);
        var firstId = first.Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId!.Value;
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var firstChange = (await store.GetAsync(firstId, default))!;
        Assert.True(firstChange.IsTrial);
        Assert.Equal(trial.Id, firstChange.Origin.RunId);

        // The decision wakes the agent in the same conversation: what it proposes then is trial too.
        await shop.Vetoable.RejectAsync(firstId, Principal.Human("priya"), "no");
        while (await shop.Services.GetRequiredService<VetoableDispatcher<ShopDb>>().DispatchOnceAsync(default) > 0) { }
        var all = await store.ListAsync([ChangeSetStatus.Pending], 10, default);
        var second = Assert.Single(all);
        Assert.NotEqual(firstId, second.Id);
        Assert.True(second.IsTrial);
        Assert.True((await shop.Services.GetRequiredService<IAgentConversationStore>().GetAsync(trial.Id, default))!.IsTrial); // kept through the resume

        // The mark cannot be changed by a save: the store refuses.
        var saved = (await shop.Services.GetRequiredService<IAgentConversationStore>().GetAsync(trial.Id, default))!;
        var flipped = new AgentConversation { Id = saved.Id, Principal = saved.Principal, Messages = saved.Messages, Version = saved.Version, Audience = saved.Audience, IsTrial = false, CreatedAtUtc = saved.CreatedAtUtc };
        Assert.False(await TryOrRefuse(shop, flipped, saved.Version));
    }

    private static async Task<bool> TryOrRefuse(Shop shop, AgentConversation c, long version)
    {
        try { return await shop.Services.GetRequiredService<IAgentConversationStore>().TrySaveAsync(c, version, default); }
        catch (InvalidOperationException) { return false; }
    }

    [Fact]
    public async Task A_trial_conversation_of_a_trigger_stays_trial()
    {
        var (shop, _, _) = World(_ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "rehearsal" }), _ => ScriptedChat.Say("Proposed."));
        await using var _ = shop;
        var run = new AgentTriggerRun(Principal.Human("jordan").Via(Principal.Agent("agent:assistant")), "refund", IsTrial: true);
        await new AgentTrigger("rehearse", _ => run, shop.Services).HandleAsync(new OutboxMessage("t1", Guid.Empty, "trigger:rehearse", "x", "{}"), default);
        var change = Assert.Single(await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 10, default));
        Assert.True(change.IsTrial);
    }
}
