using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vetoable.EntityFrameworkCore.Tests;
using Vetoable.Mcp;

namespace Vetoable.Agent.Tests;

/// <summary>ADR 0020 §3-4: proposals per run and per agent in a window, refused in words and logged; an identical change still waiting is answered, not proposed again.</summary>
public class ProposalLimitsTests
{
    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));
    private static readonly Principal Priya = Principal.Human("priya").Via(Principal.Agent("agent:refunds"));

    private static readonly Principal JordanFlags = Principal.Human("jordan").Via(Principal.Agent("agent:flags"));

    /// <summary>One clock for the changes' creation and the guard's windows.</summary>
    private sealed class Clock : TimeProvider, IVetoableClock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class TestLog : ILogger<AgentProposals>
    {
        public List<string> Lines { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f) => Lines.Add($"{level}: {f(state, ex)}");
    }

    private static ChatResponse Refund(int order, decimal amount) => ScriptedChat.Call("refunds_issue", new { orderId = order, amount, reason = "damaged" });

    private sealed record Rig(Shop Shop, VetoableAgent Agent, Clock Clock, TestLog Log) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Shop.DisposeAsync();
        public async Task<int> Pending()
        {
            await using var scope = Shop.Services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 500, default)).Count;
        }
    }

    private static Rig Make(ScriptedChat chat)
    {
        var clock = new Clock();
        var shop = new Shop(autoApply: false,
            extra: s => s.AddSingleton<IChatClient>(chat).AddSingleton<IVetoableClock>(clock).AddScoped<FlagActions>().AddVetoableAgent(),
            configureVetoable: v => { v.AddActions<FlagActions>(); v.AddAgentProfile("agent:flags", ["orders.flag"], ["Order"]); });
        var log = new TestLog();
        var agent = new VetoableAgent(chat, shop.Services.GetRequiredService<VetoableToolset>(), null, new AgentProposals(shop.Services, clock, log));
        return new Rig(shop, agent, clock, log);
    }

    private static async Task<List<AgentStep>> Run(VetoableAgent agent, Principal who, AgentLimits limits)
    {
        var steps = new List<AgentStep>();
        await foreach (var s in agent.RunAsync(new AgentRunRequest(who, [new ChatMessage(ChatRole.User, "refund")]) { Limits = limits })) steps.Add(s);
        return steps;
    }

    private static List<string> Results(List<AgentStep> steps) => steps.Where(s => s.Kind == AgentStepKind.ToolResult).Select(s => s.Json!).ToList();

    [Fact]
    public async Task A_run_proposes_at_most_its_limit_the_rest_is_refused_in_words_and_logged()
    {
        var chat = new ScriptedChat(_ => Refund(1048, 1m), _ => Refund(1048, 2m), _ => Refund(1049, 3m), _ => ScriptedChat.Say("done"));
        await using var rig = Make(chat);
        var steps = await Run(rig.Agent, Jordan, new AgentLimits { MaxProposalsPerRun = 2 });
        Assert.Equal(2, steps.Count(s => s.Kind == AgentStepKind.Proposed));
        Assert.Contains("Not run: At most 2 changes per run: ask the person before proposing more.", Results(steps)[2]);
        // The model got the refusal as the call's answer.
        Assert.Contains("At most 2 changes per run", System.Text.Json.JsonSerializer.Serialize(chat.Calls[3].Last().Contents.OfType<FunctionResultContent>().Single().Result));
        Assert.Contains(rig.Log.Lines, l => l.StartsWith("Warning:") && l.Contains("agent:refunds") && l.Contains("refunds_issue") && l.Contains("At most 2"));
    }

    [Fact]
    public async Task An_agent_proposes_at_most_its_limit_in_the_window_across_runs_then_again_after_it()
    {
        var chat = new ScriptedChat(_ => Refund(1048, 1m), _ => ScriptedChat.Say("ok"));
        await using var rig = Make(chat);
        var limits = new AgentLimits { MaxProposalsPerAgent = 2, ProposalWindow = TimeSpan.FromHours(1) };
        var amounts = new Queue<decimal>([1m, 2m, 3m, 4m]);
        async Task<List<AgentStep>> Once(Principal who)
        {
            var c = new ScriptedChat(_ => Refund(1048, amounts.Dequeue()), _ => ScriptedChat.Say("ok"));
            var a = new VetoableAgent(c, rig.Shop.Services.GetRequiredService<VetoableToolset>(), null, Proposals);
            return await Run(a, who, limits);
        }
        Proposals = new AgentProposals(rig.Shop.Services, rig.Clock, rig.Log);
        Assert.Single(await Once(Jordan), s => s.Kind == AgentStepKind.Proposed);
        Assert.Single(await Once(Priya), s => s.Kind == AgentStepKind.Proposed); // the same agent for another person
        var third = await Once(Jordan);
        Assert.DoesNotContain(third, s => s.Kind == AgentStepKind.Proposed);
        Assert.Contains("This assistant already proposed 2 changes in the last hour", Results(third).Single());
        rig.Clock.Now += TimeSpan.FromMinutes(61);
        Assert.Single(await Once(Jordan), s => s.Kind == AgentStepKind.Proposed);
    }

    private AgentProposals Proposals { get; set; } = null!;

    [Fact]
    public async Task The_same_change_still_waiting_is_answered_with_that_change_not_proposed_again_and_not_counted()
    {
        // A, A again, then B, with room for two: the repeat is answered with A's card and does not use the room B needs.
        var chat = new ScriptedChat(_ => Refund(1048, 5m), _ => Refund(1048, 5m), _ => Refund(1049, 7m), _ => ScriptedChat.Say("done"));
        await using var rig = Make(chat);
        var steps = await Run(rig.Agent, Jordan, new AgentLimits { MaxProposalsPerRun = 2 });
        var ids = steps.Where(s => s.Kind == AgentStepKind.Proposed).Select(s => s.ChangeSetId).ToList();
        Assert.Equal(3, ids.Count);
        Assert.Equal(ids[0], ids[1]); // the same card, not a second one
        Assert.NotEqual(ids[0], ids[2]);
        Assert.Contains("\"merged\":true", Results(steps)[1]);
        Assert.Contains("The same change is already waiting for approval; no new one was made.", Results(steps)[1]);
        Assert.DoesNotContain(Results(steps), r => r.Contains("Not run"));
        Assert.Equal(2, await rig.Pending());
    }

    private static ChatResponse Flag(string reason) => ScriptedChat.Call("orders_flag", new { orderId = 1048, reason });

    private static VetoableAgent Again(Rig rig, params Func<IList<ChatMessage>, ChatResponse>[] script) =>
        new(new ScriptedChat(script), rig.Shop.Services.GetRequiredService<VetoableToolset>(), null, new AgentProposals(rig.Shop.Services, rig.Clock, rig.Log));

    private static List<Guid?> Cards(List<AgentStep> steps) => steps.Where(s => s.Kind == AgentStepKind.Proposed).Select(s => s.ChangeSetId).ToList();

    [Fact]
    public async Task An_instant_repeat_in_a_later_run_within_the_window_is_merged()
    {
        var chat = new ScriptedChat(_ => Refund(1048, 5m), _ => ScriptedChat.Say("done"));
        await using var rig = Make(chat);
        var first = Cards(await Run(rig.Agent, Jordan, new AgentLimits())).Single();
        rig.Clock.Now += TimeSpan.FromMinutes(9);
        var steps = await Run(Again(rig, _ => Refund(1048, 5m), _ => ScriptedChat.Say("done")), Jordan, new AgentLimits());
        Assert.Equal(first, Cards(steps).Single());
        Assert.Contains("\"merged\":true", Results(steps).Single());
        Assert.Equal(1, await rig.Pending());
    }

    [Fact]
    public async Task A_repeat_in_the_same_run_is_merged_however_long_the_run_took()
    {
        Rig? rig = null;
        var chat = new ScriptedChat(_ => Refund(1048, 5m), _ => { rig!.Clock.Now += TimeSpan.FromMinutes(30); return Refund(1048, 5m); }, _ => ScriptedChat.Say("done"));
        await using var made = Make(chat);
        rig = made;
        var cards = Cards(await Run(made.Agent, Jordan, new AgentLimits()));
        Assert.Equal(2, cards.Count);
        Assert.Equal(cards[0], cards[1]);
        Assert.Equal(1, await made.Pending());
    }

    [Fact]
    public async Task The_same_proposal_after_the_window_is_a_new_card()
    {
        var chat = new ScriptedChat(_ => Refund(1048, 5m), _ => ScriptedChat.Say("done"));
        await using var rig = Make(chat);
        var first = Cards(await Run(rig.Agent, Jordan, new AgentLimits())).Single();
        rig.Clock.Now += TimeSpan.FromMinutes(11);
        var steps = await Run(Again(rig, _ => Refund(1048, 5m), _ => ScriptedChat.Say("done")), Jordan, new AgentLimits());
        Assert.NotEqual(first, Cards(steps).Single());
        Assert.DoesNotContain("merged", Results(steps).Single());
        Assert.Equal(2, await rig.Pending());
        // A shorter window is an option.
        rig.Clock.Now += TimeSpan.FromMinutes(1);
        var third = await Run(Again(rig, _ => Refund(1048, 5m), _ => ScriptedChat.Say("done")), Jordan, new AgentLimits { DuplicateWindow = TimeSpan.FromSeconds(30) });
        Assert.DoesNotContain(Cards(third).Single(), new[] { first });
        Assert.Equal(3, await rig.Pending());
    }

    [Fact]
    public async Task The_same_diff_with_another_reason_is_a_new_card_that_keeps_its_own_reason()
    {
        var chat = new ScriptedChat(_ => Flag("customer called twice"), _ => Flag("payment looks odd"), _ => ScriptedChat.Say("done"));
        await using var rig = Make(chat);
        var steps = await Run(rig.Agent, JordanFlags, new AgentLimits());
        var cards = Cards(steps);
        Assert.Equal(2, cards.Distinct().Count());
        await using var scope = rig.Shop.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IChangeSetStore>();
        var a = (await store.GetAsync(cards[0]!.Value, default))!;
        var b = (await store.GetAsync(cards[1]!.Value, default))!;
        Assert.Equal(a.Fingerprint, b.Fingerprint); // the same diff
        Assert.Contains("customer called twice", a.Action.ArgumentsJson);
        Assert.Contains("payment looks odd", b.Action.ArgumentsJson);
    }

    [Fact]
    public async Task The_same_call_after_the_data_moved_is_another_change()
    {
        var chat = new ScriptedChat(_ => Refund(1048, 5m), _ => ScriptedChat.Say("done"));
        await using var rig = Make(chat);
        var first = (await Run(rig.Agent, Jordan, new AgentLimits())).Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId;
        await using (var scope = rig.Shop.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            db.Orders.Single(o => o.Id == 1048).Refunded = 1m; // someone refunded by hand meanwhile: the same call is another diff
            await db.SaveChangesAsync();
        }
        var second = (await Run(Again(rig, _ => Refund(1048, 5m), _ => ScriptedChat.Say("done")), Jordan, new AgentLimits())).Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId;
        Assert.NotEqual(first, second);
        Assert.Equal(2, await rig.Pending());
    }

    [Fact]
    public async Task Another_amount_or_another_person_is_another_change()
    {
        var chat = new ScriptedChat(_ => Refund(1048, 5m), _ => Refund(1048, 6m), _ => ScriptedChat.Say("done"));
        await using var rig = Make(chat);
        var steps = await Run(rig.Agent, Jordan, new AgentLimits());
        var ids = steps.Where(s => s.Kind == AgentStepKind.Proposed).Select(s => s.ChangeSetId).Distinct().ToList();
        Assert.Equal(2, ids.Count);
        var again = new ScriptedChat(_ => Refund(1048, 5m), _ => ScriptedChat.Say("done"));
        var agent = new VetoableAgent(again, rig.Shop.Services.GetRequiredService<VetoableToolset>(), null, new AgentProposals(rig.Shop.Services, rig.Clock, rig.Log));
        var other = await Run(agent, Priya, new AgentLimits()); // the same refund, asked for by another person: their own change
        Assert.DoesNotContain(other.Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId, ids);
        Assert.Equal(3, await rig.Pending());
    }

    [Fact]
    public async Task Without_the_service_the_run_limit_still_holds()
    {
        var chat = new ScriptedChat(_ => Refund(1048, 1m), _ => Refund(1048, 2m), _ => ScriptedChat.Say("done"));
        await using var shop = new Shop(autoApply: false, extra: s => s.AddSingleton<IChatClient>(chat).AddVetoableAgent());
        var agent = new VetoableAgent(chat, shop.Services.GetRequiredService<VetoableToolset>());
        var steps = await Run(agent, Jordan, new AgentLimits { MaxProposalsPerRun = 1 });
        Assert.Single(steps, s => s.Kind == AgentStepKind.Proposed);
        Assert.Contains("At most 1 changes per run", Results(steps)[1]);
    }
}

/// <summary>An action whose reason is not part of its diff: the same order flagged for two reasons is the same change.</summary>
public sealed class FlagActions(ShopDb db)
{
    [AgentAction("orders.flag", Description = "Flag an order for a closer look")]
    public async Task Flag(int orderId, string reason, CancellationToken ct)
    {
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        order.Status = "Flagged";
        await db.SaveChangesAsync(ct);
    }
}
