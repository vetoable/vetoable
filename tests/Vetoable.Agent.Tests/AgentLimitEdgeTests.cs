using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Agent.Tests;

/// <summary>
/// ADR 0007, ADR 0020: a run stops when it reaches a limit (reaching it is enough), counts tokens and cost from what the model
/// reports, and answers every call the model made - also the ones it did not run - so the conversation stays valid.
/// </summary>
public class AgentLimitEdgeTests
{
    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    private static ChatResponse Read(long input, long output) =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(Guid.NewGuid().ToString("N"), "describe_model", new Dictionary<string, object?>())]))
        { Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output } };

    private static async Task<List<AgentStep>> Run(Func<IList<ChatMessage>, ChatResponse> model, AgentLimits limits, IList<ChatMessage>? conversation = null)
    {
        var chat = new ScriptedChat(model);
        await using var shop = new Shop(autoApply: false, extra: s => s.AddSingleton<IChatClient>(chat).AddVetoableAgent());
        var steps = new List<AgentStep>();
        var request = new AgentRunRequest(Jordan, conversation ?? [new ChatMessage(ChatRole.User, "go")]) { Limits = limits };
        await foreach (var s in shop.Services.GetRequiredService<VetoableAgent>().RunAsync(request)) steps.Add(s);
        return steps;
    }

    [Fact]
    public async Task Reaching_the_token_limit_stops_the_run_and_tokens_are_input_plus_output_when_no_total_is_given()
    {
        var steps = await Run(_ => Read(600, 400), new AgentLimits { MaxTokens = 2000 });
        Assert.Equal(AgentStopReasons.Tokens, steps[^1].Text);
        Assert.Equal((2, 2000L), (steps[^1].Usage!.ModelCalls, steps[^1].Usage!.Tokens));
    }

    [Fact]
    public async Task Cost_counts_input_and_output_at_their_prices_and_reaching_the_limit_stops_the_run()
    {
        var steps = await Run(_ => Read(1000, 400), new AgentLimits { MaxCost = 0.009m, InputPricePerMillionTokens = 1m, OutputPricePerMillionTokens = 10m });
        Assert.Equal(AgentStopReasons.Cost, steps[^1].Text);
        Assert.Equal((2, 0.01m), (steps[^1].Usage!.ModelCalls, steps[^1].Usage!.Cost)); // 0.001 + 0.004 per call
    }

    [Fact]
    public async Task Without_a_cost_limit_cost_never_stops_a_run()
    {
        var steps = await Run(_ => Read(1000, 1000), new AgentLimits { MaxCost = 0m, InputPricePerMillionTokens = 100m, MaxModelCalls = 3 });
        Assert.Equal(AgentStopReasons.ModelCalls, steps[^1].Text);
        Assert.Equal(0.3m, steps[^1].Usage!.Cost);
    }

    [Fact]
    public async Task Calls_after_a_question_to_the_user_are_answered_as_not_run()
    {
        var conversation = new List<ChatMessage> { new(ChatRole.User, "go") };
        var steps = await Run(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant,
        [
            new FunctionCallContent("q", VetoableAgent.AskUserTool, new Dictionary<string, object?> { ["question"] = "Which order?" }),
            new FunctionCallContent("d", "describe_model", null),
        ])), new AgentLimits(), conversation);
        Assert.Equal([AgentStepKind.ToolCall, AgentStepKind.ToolResult, AgentStepKind.Question], steps.Select(s => s.Kind));
        Assert.Equal("Which order?", steps[^1].Text);
        var results = conversation.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToDictionary(r => r.CallId, r => JsonSerializer.Serialize(r.Result));
        Assert.Equal("{\"error\":\"Not run.\"}", results["d"]);
    }

    [Fact]
    public async Task A_call_over_the_tool_limit_is_answered_with_the_limit_and_its_arguments_are_shown()
    {
        var conversation = new List<ChatMessage> { new(ChatRole.User, "go") };
        var steps = await Run(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant,
        [
            new FunctionCallContent("a", "describe_model", null),
            new FunctionCallContent("b", "describe_entity", new Dictionary<string, object?> { ["entity"] = "Order" }),
            new FunctionCallContent("c", "describe_model", null),
        ])), new AgentLimits { MaxToolCalls = 1 }, conversation);
        Assert.Equal([("describe_model", "{}"), ("describe_entity", "{\"entity\":\"Order\"}")],
            steps.Where(s => s.Kind == AgentStepKind.ToolCall).Select(s => (s.Tool, s.Json)));
        Assert.Equal(AgentStopReasons.ToolCalls, steps[^1].Text);
        var results = conversation.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToDictionary(r => r.CallId, r => JsonSerializer.Serialize(r.Result));
        Assert.Equal("{\"error\":\"Not run: tool call limit\"}", results["b"]);
        Assert.Equal("{\"error\":\"Not run.\"}", results["c"]);
    }
}
