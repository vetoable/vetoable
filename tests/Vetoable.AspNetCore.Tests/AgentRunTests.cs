using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §6 (design window 6): the agent's runs - its subject sees them, an operator sees all, others nothing.</summary>
public class AgentRunTests
{
    private const string R = "/vetoable/agents/runs";
    private static readonly Principal Agent = Principal.Agent("agent:refunds");

    /// <summary>A run as the built-in agent leaves it: the person's words, a call, exactly what the tool answered, the proposal.</summary>
    public static async Task<AgentConversation> Seed(WebShop shop, string id, Principal principal, Guid proposed, DateTimeOffset? at = null, string kind = AgentRunKinds.Chat)
    {
        var started = at ?? DateTimeOffset.UtcNow;
        var c = new AgentConversation
        {
            Id = id, Principal = principal, Kind = kind, CreatedAtUtc = started, UpdatedAtUtc = started.AddSeconds(5),
            Messages =
            [
                new ChatMessage(ChatRole.User, "Refund 20 on order 1048, it arrived broken"),
                new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "get", new Dictionary<string, object?> { ["entity"] = "Order", ["key"] = "1048" })]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", JsonDocument.Parse("""{"Id":1048,"Customer":"***","Paid":100}""").RootElement)]),
                new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c2", "refunds_issue", new Dictionary<string, object?> { ["orderId"] = 1048, ["amount"] = 20 })]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c2", JsonDocument.Parse($$"""{"changeSetId":"{{proposed}}","status":"Pending"}""").RootElement)]),
                new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c3", "refunds_issue", new Dictionary<string, object?> { ["orderId"] = 1048, ["amount"] = 900 })]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c3", JsonDocument.Parse("""{"error":"Refund 900 exceeds what was paid."}""").RootElement)]),
                new ChatMessage(ChatRole.Assistant, "I asked a manager to approve the refund."),
            ],
        };
        c.Proposed.Add(proposed);
        Assert.True(await shop.Services.GetRequiredService<IAgentConversationStore>().TrySaveAsync(c, 0, default));
        return c;
    }

    private static WebShop Shop(string? operators = "nora") => new(b => { if (operators is not null) b.Configuration["Vetoable:AgentOperators"] = operators; });

    private static Task<(int Status, JsonElement Body, string? ETag)> Get(WebShop shop, string? who, string path) =>
        shop.Http(who is null ? null : shop.Token(who)).Send(HttpMethod.Get, path);

    private static List<string> Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).ToList();

    [Fact]
    public async Task A_run_shows_each_step_and_exactly_what_the_agent_got_back()
    {
        await using var shop = Shop();
        var cs = Guid.NewGuid();
        await Seed(shop, "chat:jordan", Principal.Human("jordan").Via(Agent), cs);
        var (status, run, _) = await Get(shop, "jordan", $"{R}/chat:jordan");
        Assert.Equal(200, status);
        var steps = run.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal(["message", "call", "result", "call", "result", "proposed", "call", "refused", "message"], steps.Select(s => s.GetProperty("kind").GetString()));
        Assert.Equal("""{"Id":1048,"Customer":"***","Paid":100}""", steps[2].GetProperty("result").GetString()); // byte for byte
        Assert.Equal("get", steps[2].GetProperty("name").GetString());
        Assert.Equal("""{"entity":"Order","key":"1048"}""", steps[1].GetProperty("arguments").GetString());
        Assert.Equal(cs, steps[5].GetProperty("changeSetId").GetGuid());
        Assert.Equal("Refund 900 exceeds what was paid.", steps[7].GetProperty("text").GetString());
        var summary = run.GetProperty("run");
        Assert.Equal(("agent:refunds", "jordan", "chat", 9), (summary.GetProperty("agent").GetString(), summary.GetProperty("actingFor").GetString(),
            summary.GetProperty("kind").GetString(), summary.GetProperty("steps").GetInt32()));
        Assert.Equal("I asked a manager to approve the refund.", summary.GetProperty("lastStep").GetString());
        Assert.Equal([cs], summary.GetProperty("proposed").EnumerateArray().Select(p => p.GetGuid()));

        var (_, first, _) = await Get(shop, "jordan", $"{R}/chat:jordan?limit=4"); // steps in pages
        var (_, rest, _) = await Get(shop, "jordan", $"{R}/chat:jordan?limit=4&cursor={first.GetProperty("next").GetString()}");
        Assert.Equal([4, 5, 6, 7], rest.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("index").GetInt32()));
        Assert.Equal(400, (await Get(shop, "jordan", $"{R}/chat:jordan?limit=51")).Status);
    }

    [Fact]
    public async Task A_person_sees_the_runs_that_acted_for_them_an_operator_sees_all_newest_first()
    {
        await using var shop = Shop();
        var t = DateTimeOffset.UtcNow;
        await Seed(shop, "chat:jordan", Principal.Human("jordan").Via(Agent), Guid.NewGuid(), t);
        await Seed(shop, "chat:sara", Principal.Human("sara").Via(Agent), Guid.NewGuid(), t.AddMinutes(1));
        var night = Guid.NewGuid();
        await Seed(shop, "trigger:1", Agent, night, t.AddMinutes(2), AgentRunKinds.Trigger); // the agent alone: for nobody
        Assert.Equal(["chat:jordan"], Ids((await Get(shop, "jordan", R)).Body));
        Assert.Equal(["chat:jordan"], Ids((await Get(shop, "jordan", $"{R}?mine=false")).Body)); // asking for more changes nothing
        Assert.Empty(Ids((await Get(shop, "priya", R)).Body)); // an approver is not an operator
        Assert.Equal(404, (await Get(shop, "priya", $"{R}/chat:jordan")).Status);
        Assert.Equal(404, (await Get(shop, "jordan", $"{R}/chat:sara")).Status);
        Assert.Equal(404, (await Get(shop, "jordan", $"{R}/nope")).Status);
        Assert.Equal(["trigger:1", "chat:sara", "chat:jordan"], Ids((await Get(shop, "nora", R)).Body));
        Assert.Equal(["trigger:1"], Ids((await Get(shop, "nora", $"{R}?changeSet={night}")).Body));
        Assert.Equal(200, (await Get(shop, "nora", $"{R}/chat:jordan")).Status);
        Assert.Empty(Ids((await Get(shop, "nora", $"{R}?mine=true")).Body));
        var (_, p1, _) = await Get(shop, "nora", $"{R}?limit=2");
        var (_, p2, _) = await Get(shop, "nora", $"{R}?limit=2&cursor={Uri.EscapeDataString(p1.GetProperty("next").GetString()!)}");
        Assert.Equal(["chat:jordan"], Ids(p2));
        Assert.Equal(401, (await Get(shop, null, R)).Status);
    }

    [Fact]
    public async Task A_changes_own_answer_names_its_run_only_for_who_may_see_that_run()
    {
        await using var shop = Shop();
        shop.Users.Roles["nora"] = ["manager"]; // an approver who is also an operator
        var cs = await ProposeViaAgent(shop);
        await Seed(shop, "chat:jordan", Principal.Human("jordan").Via(Agent), cs);
        string? RunId(JsonElement c) => c.GetProperty("runId").GetString();
        Assert.Equal("chat:jordan", RunId((await Get(shop, "jordan", $"/vetoable/changesets/{cs}")).Body));
        Assert.Equal("chat:jordan", RunId((await Get(shop, "nora", $"/vetoable/changesets/{cs}")).Body));
        Assert.Null(RunId((await Get(shop, "priya", $"/vetoable/changesets/{cs}")).Body)); // sees the change, not the run
        Assert.Null(RunId((await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"/vetoable/changesets/{cs}/approve", new { })).Body));
        Assert.Equal("chat:jordan", RunId((await shop.Http(shop.Token("nora")).Send(HttpMethod.Post, $"/vetoable/changesets/{cs}/approve", new { })).Body));
        Assert.Null(RunId((await Get(shop, "jordan", "/vetoable/changesets")).Body.GetProperty("items")[0])); // lists leave it out
    }

    private static async Task<Guid> ProposeViaAgent(WebShop shop)
    {
        var call = shop.Services.GetRequiredService<Vetoable.ActionRegistry>().Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "late" });
        return (await shop.Services.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("jordan").Via(Agent), InitiatorKind.Agent)).Id;
    }

    [Fact]
    public async Task Anyone_who_sees_the_change_reads_how_the_agent_came_to_it_in_names_only()
    {
        await using var shop = Shop();
        var cs = await ProposeViaAgent(shop);
        await Seed(shop, "chat:jordan", Principal.Human("jordan").Via(Agent), cs);
        var change = (await Get(shop, "priya", $"/vetoable/changesets/{cs}")).Body; // an approver: no run, but its origin
        Assert.Equal(JsonValueKind.Null, change.GetProperty("runId").ValueKind);
        var work = change.GetProperty("agentWork");
        Assert.Equal(("chat", 9, true), (work.GetProperty("startedBy").GetString(), work.GetProperty("steps").GetInt32(), work.GetProperty("refused").GetBoolean()));
        Assert.Equal(["get", "refunds_issue"], work.GetProperty("tools").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(["Order"], work.GetProperty("entitiesRead").EnumerateArray().Select(t => t.GetString()));
        // every value but startedAtUtc, the only timestamp: its digits change each run ("13:42:40.399005" holds "900")
        Assert.True(DateTimeOffset.TryParse(work.GetProperty("startedAtUtc").GetString(), out _));
        var text = string.Join('\n', work.EnumerateObject()
            .Where(p => p.Name != "startedAtUtc")
            .Select(p => p.Name + "=" + p.Value.GetRawText()));
        foreach (var leak in new[] { "1048", "***", "Paid", "900", "exceeds", "broken" }) Assert.DoesNotContain(leak, text); // no values, keys or texts
        Assert.Equal(JsonValueKind.Null, (await Get(shop, "priya", "/vetoable/changesets")).Body.GetProperty("items")[0].GetProperty("agentWork").ValueKind);

        var byPerson = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, "/vetoable/changesets",
            new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 6m, reason = "late" } })).Body;
        Assert.Equal(JsonValueKind.Null, byPerson.GetProperty("agentWork").ValueKind); // a person's own proposal has none
        var overMcp = await ProposeViaAgent(shop); // no conversation holds it: an agent over MCP
        var mcp = (await Get(shop, "priya", $"/vetoable/changesets/{overMcp}")).Body.GetProperty("agentWork");
        Assert.Equal(("mcp", JsonValueKind.Null), (mcp.GetProperty("startedBy").GetString(), mcp.GetProperty("steps").ValueKind));
    }

    [Fact]
    public async Task The_origin_names_only_the_entities_this_person_may_read()
    {
        await using var shop = new WebShop(b => b.Services.AddAuthorization(o =>
            o.AddPolicy(VetoablePolicies.ReadEntity("Payroll"), p => p.RequireRole("hr"))));
        var cs = await ProposeViaAgent(shop);
        var run = new AgentConversation
        {
            Id = "chat:jordan", Principal = Principal.Human("jordan").Via(Agent), CreatedAtUtc = DateTimeOffset.UtcNow,
            Messages =
            [
                new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("a", "query", new Dictionary<string, object?> { ["entity"] = "Payroll" })]),
                new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("b", "describe_entity", new Dictionary<string, object?> { ["entity"] = "Order" })]),
            ],
        };
        run.Proposed.Add(cs);
        await shop.Services.GetRequiredService<IAgentConversationStore>().TrySaveAsync(run, 0, default);
        var work = (await Get(shop, "priya", $"/vetoable/changesets/{cs}")).Body.GetProperty("agentWork");
        Assert.Equal(["Order"], work.GetProperty("entitiesRead").EnumerateArray().Select(e => e.GetString())); // not Payroll: she may not read it
        Assert.False(work.GetProperty("refused").GetBoolean());
    }

    [Fact]
    public async Task The_operator_right_is_closed_by_default_and_never_an_agents()
    {
        await using var shop = Shop(operators: null);
        await Seed(shop, "chat:jordan", Principal.Human("jordan").Via(Agent), Guid.NewGuid());
        Assert.Empty(Ids((await Get(shop, "nora", R)).Body));
        var auth = shop.Services.GetRequiredService<IVetoableAuthorizer>();
        Assert.False(await auth.CanViewAgentRunsAsync(Principal.Human("nora"), default));
        await using var open = Shop();
        var auth2 = open.Services.GetRequiredService<IVetoableAuthorizer>();
        Assert.True(await auth2.CanViewAgentRunsAsync(Principal.Human("nora"), default));
        Assert.False(await auth2.CanViewAgentRunsAsync(Principal.Human("nora").Via(Agent), default));
        Assert.False(await ((IVetoableAuthorizer)new HostsOwn()).CanViewAgentRunsAsync(Principal.Human("nora"), default)); // a host's own authorizer: closed
    }

    private sealed class HostsOwn : IVetoableAuthorizer
    {
        public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(true);
    }
}
