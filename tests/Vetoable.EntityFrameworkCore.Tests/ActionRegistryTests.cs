using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

public sealed class RegistryActions
{
    public List<string> Calls { get; } = [];

    [AgentAction("r.hold", Description = "Hold", Category = ActionCategory.Money), RequiresApproval(2)]
    public Task Hold(int orderId, string note = "none", CancellationToken ct = default) { Calls.Add($"hold {orderId} {note}"); return Task.CompletedTask; }

    [AgentAction("r.copy")]
    public Task Copy([RefersTo<Order>] int orderId, [RefersTo<UserRole>] string role, int times) => Task.CompletedTask;

    [AgentAction("r.fail")]
    public Task Fail() => throw new BusinessRuleException("Order 7 is closed.");

    public Task NotAnAction() => Task.CompletedTask;
}

public sealed class JsonOnlyActions
{
    public Task Close(int id) => Task.CompletedTask;
    public int Count() => 0;
}

public sealed class BadReturn
{
    [AgentAction("bad.sync")]
    public int Sync() => 0;
}

public sealed class Twice
{
    [AgentAction("r.hold")]
    public Task Hold() => Task.CompletedTask;
}

public sealed class UndoToRevert
{
    [AgentAction("u.x", Undo = RevertAction.Name)]
    public Task X() => Task.CompletedTask;
}

/// <summary>
/// ADR 0011 §4, R9, ADR 0009 §2, ADR 0006: the actions the app declares - by attribute or in vetoable.json, never both - with
/// a signature hash of their code, approvals and undo checked at startup, and calls bound to their arguments.
/// </summary>
public class ActionRegistryTests
{
    private static ActionRegistry Registry(string? json = null, params Type[] types) =>
        new(types.Length == 0 ? [typeof(RegistryActions)] : types, json is null ? null : VetoableJson.Parse(json));

    [Fact]
    public void An_attribute_declares_the_name_category_approvals_and_a_hash_of_the_code()
    {
        var r = Registry();
        Assert.Equal(["r.copy", "r.fail", "r.hold"], r.Actions.Select(a => a.Name).Order());
        var hold = r.Find("r.hold")!;
        Assert.Equal((ActionCategory.Money, (int?)2), (hold.Category, hold.RequiredApprovals));
        Assert.Matches("^[0-9a-f]{64}$", hold.SignatureHash);
        Assert.Equal(hold.SignatureHash, r.CurrentSignatureHash("r.hold"));
        Assert.NotEqual(hold.SignatureHash, r.Find("r.copy")!.SignatureHash);
        Assert.Null(r.Find("nope"));
        Assert.Null(r.CurrentSignatureHash("nope"));
        Assert.Null(r.ApprovalsOf("r.copy"));
    }

    [Fact]
    public void Startup_refuses_a_sync_action_a_duplicate_name_and_an_undo_that_is_the_revert_or_missing()
    {
        Assert.Throws<InvalidOperationException>(() => Registry(null, typeof(BadReturn)));
        Assert.Throws<InvalidOperationException>(() => Registry(null, typeof(RegistryActions), typeof(Twice)));
        Assert.Throws<InvalidOperationException>(() => Registry(null, typeof(UndoToRevert)));
        Assert.Throws<InvalidOperationException>(() => Registry("""{ "actions": { "r.hold": { "undo": "r.nope" } } }"""));
        Assert.Equal("r.copy", Registry("""{ "actions": { "r.hold": { "undo": "r.copy" } } }""").UndoOf("r.hold"));
        Assert.Null(Registry().UndoOf("r.hold"));
    }

    [Fact]
    public void Vetoable_json_declares_an_action_by_method_or_adds_facts_to_an_attribute()
    {
        var r = Registry($$"""
            {
              "actions": {
                "j.close": { "method": "{{typeof(JsonOnlyActions).FullName}}.Close", "description": "Close it", "label": "Close", "category": "DecisionAboutPerson", "requiresApproval": 3 },
                "j.plain": { "method": "{{typeof(JsonOnlyActions).FullName}}.Close" },
                "r.copy": { "description": "Copy it", "label": "Copy", "category": "Money", "requiresApproval": 1 },
                "r.hold": { "description": "Hold", "category": "Money", "requiresApproval": 2 }
              }
            }
            """);
        var close = r.Actions.Single(a => a.Name == "j.close");
        Assert.Equal((typeof(JsonOnlyActions), "Close", "Close it", "Close", ActionCategory.DecisionAboutPerson),
            (close.ServiceType, close.Method.Name, close.Attribute.Description, close.Attribute.Label, close.Attribute.Category));
        Assert.Equal(3, r.ApprovalsOf("j.close"));
        Assert.Equal(ActionCategory.Ordinary, r.Find("j.plain")!.Category);
        var copy = r.Actions.Single(a => a.Name == "r.copy").Attribute;
        Assert.Equal(("Copy it", "Copy", ActionCategory.Money), (copy.Description, copy.Label, copy.Category));
        Assert.Equal(1, r.ApprovalsOf("r.copy"));
        Assert.Equal(ActionCategory.Money, r.Find("r.hold")!.Category);
    }

    [Theory]
    [InlineData("""{ "actions": { "r.hold": { "method": "Vetoable.EntityFrameworkCore.Tests.JsonOnlyActions.Close" } } }""")] // both places
    [InlineData("""{ "actions": { "j.count": { "method": "Vetoable.EntityFrameworkCore.Tests.JsonOnlyActions.Count" } } }""")] // not a Task
    [InlineData("""{ "actions": { "j.none": { "description": "no method" } } }""")]
    [InlineData("""{ "actions": { "r.hold": { "description": "Other" } } }""")]
    [InlineData("""{ "actions": { "r.hold": { "category": "Ordinary" } } }""")]
    [InlineData("""{ "actions": { "r.copy": { "label": "A" } , "r.hold": { "requiresApproval": 1 } } }""")]
    [InlineData("""{ "actions": { "r.hold": { "arguments": { "orderID": { "type": "money" } } } } }""")]
    public void Vetoable_json_that_contradicts_the_code_or_names_nothing_stops_startup(string json) =>
        Assert.Throws<InvalidOperationException>(() => Registry(json));

    [Fact]
    public void An_argument_json_describes_must_exist_and_a_known_one_is_fine()
    {
        Assert.NotNull(Registry("""{ "actions": { "r.hold": { "arguments": { "note": { "type": "money" } } } } }""").Find("r.hold"));
    }

    [Fact]
    public async Task A_call_binds_its_arguments_uses_defaults_and_refuses_a_missing_one()
    {
        var r = Registry();
        var actions = new RegistryActions();
        var services = new ServiceCollection().AddSingleton(actions).BuildServiceProvider();
        await r.InvokeAsync(services, r.Call("r.hold", new { orderId = 7 }), default);
        await r.InvokeAsync(services, r.CallJson("r.hold", """{"orderId":8,"note":"vip"}"""), default);
        Assert.Equal(["hold 7 none", "hold 8 vip"], actions.Calls);
        Assert.Equal("Missing argument 'orderId'.", (await Assert.ThrowsAsync<VetoableException>(() => r.InvokeAsync(services, r.Call("r.hold", new { }), default))).Message);
        Assert.Equal("Order 7 is closed.", (await Assert.ThrowsAsync<BusinessRuleException>(() => r.InvokeAsync(services, r.Call("r.fail", new { }), default))).Message);
        Assert.Equal("Unknown action 'nope'.", Assert.Throws<VetoableException>(() => r.Call("nope", new { })).Message);
        Assert.Equal("Unknown action 'nope'.", Assert.Throws<VetoableException>(() => r.CallJson("nope", "{}")).Message);
        Assert.Equal("Unknown action 'nope'.", (await Assert.ThrowsAsync<VetoableException>(() => r.InvokeAsync(services, new ActionCall("nope", "x", "{}"), default))).Message);
        Assert.Equal(ActionCategory.Money, r.Call("r.hold", new { orderId = 1 }).Category);
    }

    [Fact]
    public void The_rows_an_action_refers_to_are_read_from_its_marked_arguments()
    {
        var r = Registry();
        Assert.Equal([(typeof(Order), "1048"), (typeof(UserRole), "admin")], r.References(r.Call("r.copy", new { orderId = 1048, role = "admin", times = 2 })));
        Assert.Equal([(typeof(Order), "1048")], r.References(r.Call("r.copy", new { orderId = 1048 })));
        Assert.Empty(r.References(new ActionCall("nope", "x", "{}")));
        Assert.Empty(r.References(r.Call("r.hold", new { orderId = 1 })));
    }
}
