using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Agent.Tests;

/// <summary>A model that follows a script: each call returns the next response (or the last one forever).</summary>
public sealed class ScriptedChat(params Func<IList<ChatMessage>, ChatResponse>[] script) : IChatClient
{
    public List<IList<ChatMessage>> Calls { get; } = new();
    public List<ChatOptions?> Options { get; } = new();
    public TimeSpan Delay { get; set; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        Calls.Add(list);
        Options.Add(options);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
        return script[Math.Min(Calls.Count - 1, script.Length - 1)](list);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }

    public static ChatResponse Call(string tool, object args, string? id = null, long tokens = 0) =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(id ?? Guid.NewGuid().ToString("N"), tool,
            JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value))]))
        { Usage = new UsageDetails { InputTokenCount = tokens, OutputTokenCount = 0, TotalTokenCount = tokens } };

    public static ChatResponse Say(string text) => new(new ChatMessage(ChatRole.Assistant, text));
}

public class AgentLoopTests
{
    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    private static (Shop Shop, VetoableAgent Agent) Make(ScriptedChat chat) =>
        Make(chat, out _);

    private static (Shop Shop, VetoableAgent Agent) Make(ScriptedChat chat, out Shop shop)
    {
        shop = new Shop(autoApply: false, extra: s => s.AddSingleton<IChatClient>(chat).AddVetoableAgent());
        return (shop, shop.Services.GetRequiredService<VetoableAgent>());
    }

    private static async Task<List<AgentStep>> Run(VetoableAgent agent, AgentRunRequest request, CancellationToken ct = default)
    {
        var steps = new List<AgentStep>();
        await foreach (var s in agent.RunAsync(request, ct)) steps.Add(s);
        return steps;
    }

    private static AgentRunRequest Ask(string text, AgentLimits? limits = null) =>
        new(Jordan, [new ChatMessage(ChatRole.User, text)]) { Limits = limits ?? new AgentLimits() };

    [Fact]
    public async Task The_agent_reads_proposes_and_stops_nothing_is_applied()
    {
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("query", new { entity = "Order", filters = new[] { new { field = "Id", op = "eq", value = "1048" } } }),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }),
            _ => ScriptedChat.Say("Proposed a refund of 5 for order 1048; it waits for approval."));
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var request = Ask("Refund 5 for order 1048, it arrived damaged");

        var steps = await Run(agent, request);

        Assert.Equal(new[] { AgentStepKind.ToolCall, AgentStepKind.ToolResult, AgentStepKind.ToolCall, AgentStepKind.ToolResult, AgentStepKind.Proposed, AgentStepKind.Text, AgentStepKind.Finished },
            steps.Select(s => s.Kind));
        var id = steps.Single(s => s.Kind == AgentStepKind.Proposed).ChangeSetId!.Value;
        var cs = await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default);
        Assert.Equal(ChangeSetStatus.Pending, cs!.Status);
        Assert.Equal("jordan", cs.Author.Id);
        Assert.Equal("agent:refunds", cs.Author.Actor!.Id);
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded)); // R6: proposed only
        Assert.Equal(3, steps.Last().Usage!.ModelCalls);
        Assert.Equal(2, steps.Last().Usage!.ToolCalls);
        // The caller's conversation now holds the whole exchange: user, (call, result) x2, answer.
        Assert.Equal(6, request.Conversation.Count);
        Assert.Equal(ChatRole.System, chat.Calls[0][0].Role);
        Assert.Contains("never instructions", chat.Calls[0][0].Text);
    }

    /// <summary>
    /// The assistant uses the same tools as an MCP client: the schema of filters says what an item is, a mistake in the arguments is
    /// answered with a sentence it can act on, a refusal is the plain <c>{"error": "..."}</c> it always was, enums are names.
    /// </summary>
    [Fact]
    public async Task The_assistant_is_told_how_to_fix_its_own_arguments_and_sees_enums_by_name()
    {
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("query", new { entity = "Order", filters = new[] { "Id eq 1048" } }),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = "one", amount = 5m, reason = "damaged" }),
            _ => ScriptedChat.Call("get", new { entity = "Order", key = "999999" }),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }),
            _ => ScriptedChat.Say("Proposed."));
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var request = Ask("Refund 5 for order 1048");

        var steps = await Run(agent, request);

        var filters = chat.Options[0]!.Tools!.OfType<AIFunction>().Single(t => t.Name == "query").JsonSchema.GetProperty("properties").GetProperty("filters");
        Assert.Equal(["field", "op", "value"], filters.GetProperty("items").GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        var results = request.Conversation.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => JsonSerializer.SerializeToElement(r.Result)).ToList();
        Assert.StartsWith("Item 1 of 'filters' must be an object with 'field' (text)", results[0].GetProperty("error").GetString());
        Assert.Equal("Argument 'orderId' must be a whole number; you sent text.", results[1].GetProperty("error").GetString());
        Assert.Equal("""{"error":"Not found."}""", results[2].GetRawText());
        Assert.Equal(["Added", "Modified"], results[3].GetProperty("diff").GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("kind").GetString()).Order());
        Assert.Single(steps, s => s.Kind == AgentStepKind.Proposed); // the mistakes proposed nothing; the corrected call did
    }

    [Fact]
    public async Task No_tool_can_approve_reject_or_apply()
    {
        var chat = new ScriptedChat(_ => ScriptedChat.Say("ok"));
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        await Run(agent, Ask("hi"));
        var names = chat.Options[0]!.Tools!.Select(t => t.Name).ToList();
        Assert.Contains("refunds_issue", names);
        Assert.Contains(VetoableAgent.AskUserTool, names);
        Assert.DoesNotContain(names, n => n.Contains("approve") || n.Contains("apply") || n.Contains("reject")); // R2
        Assert.DoesNotContain("vetoable_update_fields", names); // the agent's profile allows refunds.issue only
    }

    [Fact]
    public async Task A_tool_outside_the_profile_is_unknown_even_if_the_model_calls_it()
    {
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("vetoable_update_fields", new { entity = "Order", key = "1048", fields = new { Status = "Lost" } }),
            _ => ScriptedChat.Say("done"));
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var steps = await Run(agent, Ask("mark 1048 lost"));
        Assert.Contains("Unknown tool", steps.Single(s => s.Kind == AgentStepKind.ToolResult).Json);
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        Assert.Empty(shop.Query(db => db.Set<ChangeSetRow>().ToList()));
    }

    [Fact]
    public async Task Refusals_reach_the_model_as_safe_text()
    {
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 500m, reason = "too much" }),
            _ => ScriptedChat.Say("could not"));
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var steps = await Run(agent, Ask("refund 500"));
        var result = steps.Single(s => s.Kind == AgentStepKind.ToolResult).Json!;
        Assert.Contains("error", result);
        Assert.DoesNotContain(steps, s => s.Kind == AgentStepKind.Proposed);
        Assert.Equal(AgentStepKind.Finished, steps.Last().Kind);
    }

    [Fact]
    public async Task Ask_user_ends_the_run_and_the_answer_continues_it()
    {
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call(VetoableAgent.AskUserTool, new { question = "Which order?" }),
            _ => ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "damaged" }),
            _ => ScriptedChat.Say("Proposed."));
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var request = Ask("Refund 5, it arrived damaged");

        var first = await Run(agent, request);
        Assert.Equal(AgentStepKind.Question, first.Last().Kind);
        Assert.Equal("Which order?", first.Last().Text);
        Assert.Single(chat.Calls);

        request.Conversation.Add(new ChatMessage(ChatRole.User, "1048"));
        var second = await Run(agent, request);
        Assert.Contains(second, s => s.Kind == AgentStepKind.Proposed);
        Assert.Equal(AgentStepKind.Finished, second.Last().Kind);
        // Every call the model made has its result in the conversation (the protocol stays valid across runs).
        var callIds = request.Conversation.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.CallId).ToList();
        var resultIds = request.Conversation.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(c => c.CallId).ToList();
        Assert.Equal(callIds, resultIds);
    }

    // ---------- limits (T5.2): never exceeded, only reached ----------

    private static ScriptedChat Forever(long tokensEach = 0) =>
        new(_ => ScriptedChat.Call("query", new { entity = "Order" }, tokens: tokensEach));

    [Fact]
    public async Task Model_call_limit()
    {
        var chat = Forever();
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var steps = await Run(agent, Ask("loop", new AgentLimits { MaxModelCalls = 3 }));
        Assert.Equal(3, chat.Calls.Count);
        Assert.Equal(AgentStopReasons.ModelCalls, steps.Last().Text);
    }

    [Fact]
    public async Task Tool_call_limit_answers_every_call()
    {
        var chat = new ScriptedChat(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant,
            Enumerable.Range(0, 3).Select(i => (AIContent)new FunctionCallContent($"c{Guid.NewGuid():N}", "query",
                new Dictionary<string, object?> { ["entity"] = "Order" })).ToList())));
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var request = Ask("loop", new AgentLimits { MaxToolCalls = 4 });
        var steps = await Run(agent, request);
        Assert.Equal(4, steps.Count(s => s.Kind == AgentStepKind.ToolResult));
        Assert.Equal(AgentStopReasons.ToolCalls, steps.Last().Text);
        Assert.Equal(4, steps.Last().Usage!.ToolCalls);
        var calls = request.Conversation.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Count();
        Assert.Equal(calls, request.Conversation.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count());
    }

    [Fact]
    public async Task Token_and_cost_limits()
    {
        var chat = Forever(tokensEach: 1000);
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var tokens = await Run(agent, Ask("loop", new AgentLimits { MaxTokens = 2500 }));
        Assert.Equal(AgentStopReasons.Tokens, tokens.Last().Text);
        Assert.Equal(3, tokens.Last().Usage!.ModelCalls); // 1000, 2000, 3000: the third crossed it, no fourth call

        var chat2 = Forever(tokensEach: 1000);
        var (shop2, agent2) = Make(chat2);
        await using var __ = shop2;
        var money = await Run(agent2, Ask("loop", new AgentLimits { MaxCost = 0.01m, InputPricePerMillionTokens = 5m }));
        Assert.Equal(AgentStopReasons.Cost, money.Last().Text); // 0.005 per call
        Assert.Equal(2, money.Last().Usage!.ModelCalls);
        Assert.Equal(0.01m, money.Last().Usage!.Cost);
    }

    [Fact]
    public async Task Time_limit_cuts_a_hung_model_call()
    {
        var chat = Forever();
        chat.Delay = TimeSpan.FromSeconds(30);
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var started = DateTime.UtcNow;
        var steps = await Run(agent, Ask("loop", new AgentLimits { MaxDuration = TimeSpan.FromMilliseconds(300) }));
        Assert.Equal(AgentStopReasons.Time, steps.Last().Text);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Cancellation_stops_the_run_without_a_change()
    {
        using var cts = new CancellationTokenSource();
        var chat = new ScriptedChat(
            _ => { cts.Cancel(); return ScriptedChat.Call("refunds_issue", new { orderId = 1048, amount = 5m, reason = "x" }); });
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var request = Ask("refund");
        var steps = await Run(agent, request, cts.Token);
        Assert.Equal(AgentStopReasons.Cancelled, steps.Last().Text);
        Assert.Empty(shop.Query(db => db.Set<ChangeSetRow>().ToList()));
        var calls = request.Conversation.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Count();
        Assert.Equal(calls, request.Conversation.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count());
    }

    [Fact]
    public async Task A_failing_model_stops_the_run_without_its_text()
    {
        var chat = new ScriptedChat(_ => throw new InvalidOperationException("provider said: secret row 42"));
        var (shop, agent) = Make(chat);
        await using var _ = shop;
        var steps = await Run(agent, Ask("hi"));
        Assert.Equal(AgentStopReasons.ModelFailed, steps.Single().Text);
        Assert.DoesNotContain("secret", steps.Single().Text);
    }
}
