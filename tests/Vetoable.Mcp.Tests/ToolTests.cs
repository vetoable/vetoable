using Vetoable.EntityFrameworkCore;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Mcp.Tests;

public class ToolTests
{
    private static Shop NewShop(Action<VetoableToolOptions>? configure = null) =>
        new(extra: s => s.AddMcpServer().WithVetoableTools(configure));

    private static AIFunction Tool(Shop shop, string name) =>
        shop.Services.GetRequiredService<VetoableToolset>().CreateTools().Single(t => t.Name == name);

    private static async Task<JsonElement> Call(Shop shop, string tool, object args)
    {
        var dict = JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        var result = await Tool(shop, tool).InvokeAsync(new AIFunctionArguments(dict));
        return JsonSerializer.SerializeToElement(result);
    }

    [Fact]
    public async Task Tools_are_listed_for_mcp_and_none_can_approve_or_apply()
    {
        await using var shop = NewShop();
        var names = shop.Services.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).ToList();

        Assert.Equal(new[] { "describe_entity", "describe_model", "get", "orders_broken", "orders_hold", "query", "refunds_issue", "vetoable_changeset_status", "vetoable_update_fields" }, names.OrderBy(n => n, StringComparer.Ordinal));
        Assert.DoesNotContain(names, n => n.Contains("approve") || n.Contains("apply") || n.Contains("reject")); // R2
    }

    [Fact]
    public async Task Agent_profile_limits_action_tools()
    {
        await using var shop = NewShop(o => o.AgentId = "agent:refunds"); // profile: refunds.issue only
        var names = shop.Services.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).ToList();
        Assert.Contains("refunds_issue", names);
        Assert.DoesNotContain("vetoable_update_fields", names);
    }

    [Fact]
    public async Task Action_tool_schema_comes_from_the_method_signature()
    {
        await using var shop = NewShop();
        var schema = Tool(shop, "refunds_issue").JsonSchema;
        Assert.Equal("number", schema.GetProperty("properties").GetProperty("amount").GetProperty("type").GetString());
        Assert.Equal(["orderId", "amount", "reason"], schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Query_filters_masks_sensitive_and_hides_hidden_fields()
    {
        await using var shop = NewShop();
        var rows = await Call(shop, "query", new { entity = "Order", filters = new[] { new { field = "Paid", op = "gte", value = 50 } } });

        var row = Assert.Single(rows.EnumerateArray());
        Assert.Equal(1049, row.GetProperty("Id").GetInt32());
        Assert.Equal("***", row.GetProperty("Customer").GetString());
        Assert.False(row.TryGetProperty("InternalNote", out _));
    }

    [Fact]
    public async Task Get_returns_one_record_and_unknown_entity_is_a_readable_error()
    {
        await using var shop = NewShop();
        Assert.Equal(20, (await Call(shop, "get", new { entity = "Order", key = "1048" })).GetProperty("Paid").GetDecimal());
        Assert.True((await Call(shop, "query", new { entity = "Secrets" })).TryGetProperty("error", out _));
    }

    [Fact]
    public async Task Action_tool_proposes_a_changeset_and_changes_nothing()
    {
        await using var shop = NewShop();
        var result = await Call(shop, "refunds_issue", new { orderId = 1048, amount = 20, reason = "damaged" });

        Assert.Equal("Pending", result.GetProperty("status").GetString());
        Assert.Equal(2, result.GetProperty("requiredApprovals").GetInt32());
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
        var id = result.GetProperty("changeSetId").GetGuid();
        Assert.Equal(ChangeSetStatus.Pending, (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default))!.Status);
    }

    [Fact]
    public async Task Update_fields_respects_read_only_hidden_and_keys()
    {
        await using var shop = NewShop();
        Assert.True((await Call(shop, "vetoable_update_fields", new { entity = "TaxRate", key = "1", fields = new { Rate = 0.2 } })).TryGetProperty("error", out _));
        Assert.True((await Call(shop, "vetoable_update_fields", new { entity = "Order", key = "1049", fields = new { InternalNote = "x" } })).TryGetProperty("error", out _));
        Assert.True((await Call(shop, "vetoable_update_fields", new { entity = "Order", key = "1049", fields = new { Id = 5 } })).TryGetProperty("error", out _));

        var ok = await Call(shop, "vetoable_update_fields", new { entity = "Order", key = "1049", fields = new { Status = "OnHold" } });
        Assert.Equal("Pending", ok.GetProperty("status").GetString());
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1049).Status));
    }

    [Fact]
    public async Task Agent_cannot_change_a_sensitive_field_N6()
    {
        await using var shop = NewShop();
        var r = await Call(shop, "vetoable_update_fields", new { entity = "Order", key = "1048", fields = new { Customer = "Sam Smith" } });
        Assert.Contains("sensitive", r.GetProperty("error").GetString());
        Assert.Equal(0, shop.Query(db => db.Set<Vetoable.EntityFrameworkCore.ChangeSetRow>().Count()));
    }

    [Fact]
    public async Task Diff_shown_to_agent_masks_sensitive_values_changed_by_people()
    {
        await using var shop = NewShop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call(BuiltInActionNames.UpdateFields,
            new { entity = "Order", key = "1048", fields = new Dictionary<string, object> { ["Customer"] = "Sam Smith" } }), Principal.Human("jordan"), InitiatorKind.Human);
        var view = shop.Services.GetRequiredService<VetoableToolset>().View();
        var field = (await view.DiffAsync(cs.Diff, default)).Changes.Single().Fields.Single(f => f.Field == "Customer");
        Assert.Equal(("***", "***"), (field.Before, field.After));
    }

    [Fact]
    public async Task Describe_model_does_not_reveal_hidden_fields()
    {
        await using var shop = NewShop();
        var md = (await Call(shop, "describe_model", new { })).GetString()!;
        Assert.Contains("## Order", md);
        Assert.DoesNotContain("InternalNote", md);
    }

    // ---- R10: the agent never exceeds the user it acts for, nor its own profile ----

    private static Shop ShopFor(string user, string agent = "agent:mcp") =>
        NewShop(o => { o.AgentId = agent; o.ResolveSubject = _ => Principal.Human(user); });

    [Fact]
    public async Task Proposal_is_authored_by_the_user_via_the_agent()
    {
        await using var shop = ShopFor("jordan");
        var r = await Call(shop, "refunds_issue", new { orderId = 1048, amount = 5, reason = "x" });
        var cs = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(r.GetProperty("changeSetId").GetGuid(), default))!;

        Assert.Equal("jordan", cs.Author.Id);
        Assert.Equal("agent:mcp", cs.Author.Actor!.Id);
        var audit = await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default);
        Assert.Equal("jordan via agent:mcp", audit.Single(a => a.ChangeSetId == cs.Id && a.Event == "Proposed").ActorId);
    }

    [Fact]
    public async Task Entity_the_user_cannot_read_is_invisible_and_answers_like_unknown()
    {
        await using var shop = ShopFor("jordan");
        shop.Auth.Hidden.Add("jordan:Refund");

        var md = (await Call(shop, "describe_model", new { })).GetString()!;
        Assert.DoesNotContain("## Refund", md);
        Assert.Contains("## Order", md);
        Assert.DoesNotContain("many Refund", md); // relationship to a hidden entity is gone too

        var hidden = await Call(shop, "query", new { entity = "Refund" });
        var unknown = await Call(shop, "query", new { entity = "Nope" });
        Assert.Equal(unknown.GetProperty("error").GetString()!.Replace("Nope", "X"), hidden.GetProperty("error").GetString()!.Replace("Refund", "X"));
    }

    [Fact]
    public async Task Entity_outside_the_agent_profile_is_invisible_even_if_the_user_may_read_it()
    {
        await using var shop = ShopFor("jordan", agent: "agent:refunds"); // profile entities: Order, Refund
        Assert.True((await Call(shop, "get", new { entity = "TaxRate", key = "1" })).TryGetProperty("error", out _));
        Assert.Equal(20, (await Call(shop, "get", new { entity = "Order", key = "1048" })).GetProperty("Paid").GetDecimal());
    }

    [Fact]
    public async Task Update_fields_on_an_entity_the_user_cannot_read_is_refused()
    {
        await using var shop = ShopFor("jordan");
        shop.Auth.Hidden.Add("jordan:Order");
        var r = await Call(shop, "vetoable_update_fields", new { entity = "Order", key = "1049", fields = new { Status = "OnHold" } });
        Assert.True(r.TryGetProperty("error", out _));
        Assert.Equal(0, shop.Query(db => db.Set<Vetoable.EntityFrameworkCore.ChangeSetRow>().Count()));
    }

    [Fact]
    public async Task User_without_the_right_cannot_act_through_the_agent()
    {
        await using var shop = ShopFor("marcus");
        shop.Auth.Revoked.Add("marcus");
        var r = await Call(shop, "refunds_issue", new { orderId = 1048, amount = 5, reason = "x" });
        Assert.True(r.TryGetProperty("error", out _));
        Assert.Equal(0, shop.Query(db => db.Set<Vetoable.EntityFrameworkCore.ChangeSetRow>().Count()));
    }

    // ---- AgentView: nothing leaves to the agent unless the model and the rights allow it ----

    [Fact]
    public async Task Diff_shown_to_agent_never_contains_hidden_fields_B1()
    {
        await using var shop = NewShop();
        var r = await Call(shop, "orders_hold", new { orderId = 1049, note = "do-not-show-me" });

        Assert.Equal("Pending", r.GetProperty("status").GetString());
        Assert.DoesNotContain("do-not-show-me", r.GetRawText());
        Assert.DoesNotContain("InternalNote", r.GetRawText());
        Assert.DoesNotContain("VIP", r.GetRawText()); // the old value either
        Assert.Contains("OnHold", r.GetRawText());
    }

    [Fact]
    public async Task Changes_to_entities_the_user_cannot_read_are_only_counted_B1()
    {
        await using var shop = ShopFor("jordan");
        shop.Auth.Hidden.Add("jordan:Refund");
        var r = await Call(shop, "refunds_issue", new { orderId = 1048, amount = 5, reason = "secret-reason" });

        var diff = r.GetProperty("diff");
        Assert.True(diff.GetProperty("hasChangesYouCannotSee").GetBoolean()); // that there are, never how many (F5)
        Assert.All(diff.GetProperty("changes").EnumerateArray(), c => Assert.Equal("Order", c.GetProperty("entity").GetString()));
        Assert.DoesNotContain("secret-reason", r.GetRawText());
    }

    [Theory]
    [InlineData("contains")]
    [InlineData("gt")]
    public async Task Sensitive_field_cannot_be_used_to_filter_B2(string op)
    {
        await using var shop = NewShop();
        var r = await Call(shop, "query", new { entity = "Order", filters = new[] { new { field = "Customer", op, value = "Ann" } } });
        Assert.Contains("sensitive", r.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Sensitive_field_cannot_be_used_to_sort_B2()
    {
        await using var shop = NewShop();
        Assert.Contains("sensitive", (await Call(shop, "query", new { entity = "Order", orderBy = "Customer" })).GetProperty("error").GetString());
    }

    /// <summary>Every log entry with its category, level and exception.</summary>
    private sealed class Logged : Microsoft.Extensions.Logging.ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<(string Category, Microsoft.Extensions.Logging.LogLevel Level, string Text, Exception? Exception)> Entries { get; } = new();
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string category) => new Line(this, category);
        public void Dispose() { }

        private sealed class Line(Logged all, string category) : Microsoft.Extensions.Logging.ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) =>
                all.Entries.Enqueue((category, level, format(state, ex), ex));
        }
    }

    /// <summary>"The action failed. People can see the details in the log." must be true: the call that fails is there, with its exception.</summary>
    [Fact]
    public async Task A_tool_call_that_fails_is_in_the_log_with_its_exception()
    {
        var log = new Logged();
        await using var shop = new Shop(extra: s => { s.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(log); s.AddLogging(); s.AddMcpServer().WithVetoableTools(); });

        Assert.Equal(AgentView.GenericError, (await Call(shop, "orders_broken", new { orderId = 5 })).GetProperty("error").GetString());
        var entry = Assert.Single(log.Entries, e => e.Category == "Vetoable.Tools");
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, entry.Level);
        Assert.Contains("orders_broken", entry.Text);
        Assert.IsType<ActionFailedException>(entry.Exception);
        // ... and the app's own exception, which the agent never sees, is there from the dry run that met it.
        Assert.Contains(log.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Error && e.Exception?.Message.Contains("secret=abc") == true);
    }

    /// <summary>A failure outside any action (here: the option that says who the agent acts for throws) used to leave nothing anywhere.</summary>
    [Fact]
    public async Task A_failure_before_the_action_is_in_the_log_too()
    {
        var log = new Logged();
        await using var shop = new Shop(extra: s =>
        {
            s.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(log); s.AddLogging();
            s.AddMcpServer().WithVetoableTools(o => o.ResolveSubject = _ => throw new InvalidOperationException("No service for type 'X' has been registered."));
        });

        Assert.Equal(AgentView.GenericError, (await Call(shop, "get", new { entity = "Order", key = "1048" })).GetProperty("error").GetString());
        var entry = Assert.Single(log.Entries, e => e.Category == "Vetoable.Tools");
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, entry.Level);
        Assert.Contains("No service for type 'X'", entry.Exception!.Message);
    }

    /// <summary>A refusal the agent is told in words is logged as information, with the exception: nothing a tool answers is missing from the log.</summary>
    [Fact]
    public async Task A_refusal_is_logged_as_information()
    {
        var log = new Logged();
        await using var shop = new Shop(extra: s => { s.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(log); s.AddLogging(); s.AddMcpServer().WithVetoableTools(); });

        var error = (await Call(shop, "describe_entity", new { entity = "NoSuchEntity" })).GetProperty("error").GetString();
        Assert.NotEqual(AgentView.GenericError, error);
        var entry = Assert.Single(log.Entries, e => e.Category == "Vetoable.Tools");
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, entry.Level);
        Assert.IsAssignableFrom<VetoableException>(entry.Exception);
    }

    [Fact]
    public async Task Internal_errors_never_reach_the_agent_B8()
    {
        await using var shop = NewShop();
        var error = (await Call(shop, "orders_broken", new { orderId = 5 })).GetProperty("error").GetString()!;
        Assert.Equal(AgentView.GenericError, error);
        Assert.DoesNotContain("secret", error);
    }

    [Fact]
    public async Task Business_rule_messages_do_reach_the_agent()
    {
        await using var shop = NewShop();
        var error = (await Call(shop, "refunds_issue", new { orderId = 1048, amount = 500, reason = "x" })).GetProperty("error").GetString()!;
        Assert.Contains("exceeds what was paid", error);
    }

    [Fact]
    public async Task Update_fields_checks_read_rights_in_the_core_not_only_in_mcp_B6()
    {
        await using var shop = NewShop();
        shop.Auth.Hidden.Add("jordan:Order");
        var call = shop.Actions.Call(BuiltInActionNames.UpdateFields,
            new { entity = "Order", key = "1049", fields = new Dictionary<string, object> { ["Status"] = "OnHold" } });

        await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(call, Principal.Human("jordan").Via(Principal.Agent("agent:mcp")), InitiatorKind.Agent));
        Assert.Equal(0, shop.Query(db => db.Set<Vetoable.EntityFrameworkCore.ChangeSetRow>().Count()));
    }
    [Fact]
    public async Task Agent_hears_back_about_its_own_change_and_only_its_own_E9()
    {
        // The approval and the tool's wait run at the same time. The shop's usual database is one in-memory connection, which
        // two threads cannot use at once (SQLite answers "database is locked" and the tool says only that it failed): here the
        // database is a file, so each of them has its own connection, as an app's requests do.
        var path = Path.Combine(Path.GetTempPath(), $"e9-{Guid.NewGuid():N}.db");
        await using var shop = new Shop(useDatabase: o => o.UseSqlite($"Data Source={path};Pooling=False"),
            extra: s => s.AddMcpServer().WithVetoableTools(o => { o.AgentId = "agent:refunds"; o.ResolveSubject = _ => Principal.Human("jordan"); }));
        var proposed = await Call(shop, "refunds_issue", new { orderId = 1048, amount = 5, reason = "x" });
        var id = proposed.GetProperty("changeSetId").GetString();

        // The wait returns on the first change of the change, whatever its status (the tool's promise): one approval of two.
        var approve = Task.Run(async () => { await Task.Delay(300); await shop.Vetoable.ApproveAsync(Guid.Parse(id!), Principal.Human("priya")); });
        var status = await Call(shop, "vetoable_changeset_status", new { changeSetId = id, waitSeconds = 5 });
        await approve;
        Assert.Equal(1, status.GetProperty("approvals").GetInt32()); // woke up on the change; after a timeout it would still read 0
        Assert.Equal("Pending", status.GetProperty("status").GetString()); // the second approval is still needed

        var other = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 1m, reason = "y" }), Principal.Human("marcus"), InitiatorKind.Human);
        Assert.Equal("Change not found.", (await Call(shop, "vetoable_changeset_status", new { changeSetId = other.Id.ToString() })).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Rows_cannot_be_addressed_by_a_secret_key_X16()
    {
        await using var shop = NewShop();
        var view = shop.Services.GetRequiredService<VetoableToolset>().View();
        Assert.False(view.KeyIsSecret("Order"));
    }
}

public class PerRunToolTests
{
    [Fact]
    public async Task One_toolset_serves_different_users_and_agents_per_run()
    {
        await using var shop = new Shop(extra: s => s.AddMcpServer().WithVetoableTools());
        var toolset = shop.Services.GetRequiredService<VetoableToolset>();
        shop.Auth.Hidden.Add("marcus:Order");

        var jordan = toolset.CreateTools(Principal.Human("jordan").Via(Principal.Agent("agent:refunds")));
        var marcus = toolset.CreateTools(Principal.Human("marcus").Via(Principal.Agent("agent:mcp")));

        Assert.Equal(["refunds_issue"], jordan.Select(t => t.Name).Where(n => n.Contains('_') && n is not ("describe_model" or "describe_entity" or "vetoable_changeset_status")));
        Assert.Contains(marcus, t => t.Name == "orders_hold");

        var get = new AIFunctionArguments(new Dictionary<string, object?> { ["entity"] = "Order", ["key"] = "1048" });
        var jordanRow = JsonSerializer.SerializeToElement(await jordan.Single(t => t.Name == "get").InvokeAsync(get));
        var marcusRow = JsonSerializer.SerializeToElement(await marcus.Single(t => t.Name == "get").InvokeAsync(get));
        Assert.Equal(20, jordanRow.GetProperty("Paid").GetDecimal());
        Assert.True(marcusRow.TryGetProperty("error", out _)); // Marcus may not read orders, whatever agent he uses
    }

    [Fact]
    public async Task Tools_are_never_created_for_a_person_without_an_agent()
    {
        await using var shop = new Shop(extra: s => s.AddMcpServer().WithVetoableTools());
        Assert.Throws<ArgumentException>(() => shop.Services.GetRequiredService<VetoableToolset>().CreateTools(Principal.Human("jordan")));
    }

}
