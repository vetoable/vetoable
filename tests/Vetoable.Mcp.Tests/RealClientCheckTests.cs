using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Mcp.Tests;

/// <summary>
/// What a check with a real MCP client found in the tools: a schema a client misread, mistakes of the model answered with a
/// sentence it could not act on, enums as numbers, no annotations, two sentences run together. The tools are called here as the
/// built-in assistant calls them; the same over the wire is in HttpMcpTests.
/// </summary>
public class RealClientCheckTests
{
    public sealed class PunctuationService
    {
        [AgentAction("notes.plain", Description = "Add a note")]
        public Task Plain(int orderId, CancellationToken ct) => Task.CompletedTask;

        [AgentAction("notes.stopped", Description = "Add a note. ")]
        public Task Stopped(int orderId, CancellationToken ct) => Task.CompletedTask;

        [AgentAction("notes.asked", Description = "Is the order late?")]
        public Task Asked(int orderId, CancellationToken ct) => Task.CompletedTask;

        [AgentAction("notes.silent")]
        public Task Silent(int orderId, CancellationToken ct) => Task.CompletedTask;

        [AgentAction("notes.quoted", Description = "Mark the order \"late.\"")]
        public Task Quoted(int orderId, CancellationToken ct) => Task.CompletedTask;

        [AgentAction("notes.bracketed", Description = "Add a note (shown to approvers)")]
        public Task Bracketed(int orderId, CancellationToken ct) => Task.CompletedTask;

        [AgentAction("notes.listing", Description = "Add one of:")]
        public Task Listing(int orderId, CancellationToken ct) => Task.CompletedTask;

        [AgentAction("notes.blank", Description = "   ")]
        public Task Blank(int orderId, CancellationToken ct) => Task.CompletedTask;

        [AgentAction("notes.optional", Description = "Arguments that may be left out")]
        public Task Optional(int orderId, ChangeKind kind, int? count, DateOnly day, string[] tags, List<int> numbers, int times = 1, CancellationToken ct = default) => Task.CompletedTask;

        [AgentAction("notes.typed", Description = "Arguments of every kind")]
        public Task Typed(int count, decimal amount, bool urgent, DateTime day, Guid id, ChangeKind kind, Dictionary<string, string> more, string text = "", CancellationToken ct = default) => Task.CompletedTask;
    }

    private static Shop NewShop() => new(
        extra: s => s.AddMcpServer().WithVetoableTools(o => o.AgentId = "agent:notes"),
        configureVetoable: v =>
        {
            v.AddActions<PunctuationService>();
            v.AddAgentProfile("agent:notes", ["refunds.issue", "orders.hold", "orders.broken", BuiltInActionNames.UpdateFields, "notes.plain", "notes.stopped", "notes.asked", "notes.silent", "notes.typed", "notes.quoted", "notes.bracketed", "notes.listing", "notes.blank", "notes.optional"]);
        });

    private static AIFunction Tool(Shop shop, string name) =>
        shop.Services.GetRequiredService<VetoableToolset>().CreateTools().Single(t => t.Name == name);

    private static async Task<JsonElement> CallJson(Shop shop, string tool, string json)
    {
        var dict = JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone());
        return JsonSerializer.SerializeToElement(await Tool(shop, tool).InvokeAsync(new AIFunctionArguments(dict)));
    }

    private static int Suggestions(Shop shop) => shop.Query(db => db.Set<Vetoable.EntityFrameworkCore.ChangeSetRow>().Count());

    // ---- 1. filters: an array of objects, said in the schema ----

    [Fact]
    public async Task The_schema_of_filters_says_what_an_item_is()
    {
        await using var shop = NewShop();
        var filters = Tool(shop, "query").JsonSchema.GetProperty("properties").GetProperty("filters");

        Assert.Equal("array", filters.GetProperty("type").GetString());
        var items = filters.GetProperty("items");
        Assert.Equal("object", items.GetProperty("type").GetString());
        Assert.Equal("string", items.GetProperty("properties").GetProperty("field").GetProperty("type").GetString());
        Assert.Equal("string", items.GetProperty("properties").GetProperty("op").GetProperty("type").GetString());
        Assert.Equal(["eq", "ne", "gt", "gte", "lt", "lte", "contains"], items.GetProperty("properties").GetProperty("op").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.True(items.GetProperty("properties").TryGetProperty("value", out var value));
        Assert.False(value.TryGetProperty("type", out _)); // text, a number, true or false: as the field is
        Assert.Equal(["field", "op", "value"], items.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Only_filters_has_items_and_the_other_schemas_are_as_they_were()
    {
        await using var shop = NewShop();
        Assert.Equal("""{"type":"object","properties":{"entity":{"type":"string","description":"Entity name"}},"required":["entity"]}""",
            Tool(shop, "describe_entity").JsonSchema.GetRawText());
        Assert.Equal("""{"type":"integer"}""", Tool(shop, "query").JsonSchema.GetProperty("properties").GetProperty("limit").GetRawText());
    }

    // ---- 2. a mistake in the arguments is answered with a sentence the model can act on ----

    [Theory]
    [InlineData("""{"entity":"Order","filters":"Paid gte 50"}""", "'filters' must be an array")]
    [InlineData("""{"entity":"Order","filters":{"field":"Paid","op":"gte","value":50}}""", "'filters' must be an array")]
    [InlineData("""{"entity":"Order","filters":["Paid gte 50"]}""", "Item 1 of 'filters' must be an object")]
    [InlineData("""{"entity":"Order","filters":[{"field":"Paid","op":"gte","value":50},{"field":"Paid"}]}""", "Item 2 of 'filters' must be an object")]
    [InlineData("""{"entity":"Order","filters":[{"field":"Paid","op":"gte"}]}""", "Item 1 of 'filters' must be an object")]
    [InlineData("""{"entity":"Order","filters":[{"field":7,"op":"gte","value":50}]}""", "Item 1 of 'filters' must be an object")]
    [InlineData("""{"entity":"Order","filters":[[1,2]]}""", "Item 1 of 'filters' must be an object")]
    public async Task Filters_of_a_wrong_shape_are_answered_with_the_shape(string arguments, string starts)
    {
        await using var shop = NewShop();
        var error = (await CallJson(shop, "query", arguments)).GetProperty("error").GetString()!;

        Assert.StartsWith(starts, error);
        Assert.EndsWith("""with 'field' (text), 'op' (one of eq, ne, gt, gte, lt, lte, contains) and 'value', like {"field":"Status","op":"eq","value":"Open"}.""", error);
        NothingOfTheInsides(error);
    }

    [Fact]
    public async Task Filters_written_well_still_filter_whatever_the_case_of_the_names_and_none_is_no_filter()
    {
        await using var shop = NewShop();
        Assert.Equal(1049, Assert.Single((await CallJson(shop, "query", """{"entity":"Order","filters":[{"Field":"Paid","OP":"gte","value":50}]}""")).EnumerateArray()).GetProperty("Id").GetInt32());
        Assert.Equal(2, (await CallJson(shop, "query", """{"entity":"Order","filters":null}""")).GetArrayLength());
        Assert.Equal(2, (await CallJson(shop, "query", """{"entity":"Order","filters":[]}""")).GetArrayLength());
        // null is a value: the schema requires 'value', and null is accepted for it.
        Assert.Equal(0, (await CallJson(shop, "query", """{"entity":"Order","filters":[{"field":"Region","op":"eq","value":null}]}""")).GetArrayLength()); // every order has a region
        Assert.Equal(2, (await CallJson(shop, "query", """{"entity":"Order","filters":[{"field":"Region","op":"ne","value":null}]}""")).GetArrayLength());
        // What the query itself refuses is still said in its own words.
        Assert.Equal("Operator 'like' is not supported for 'Paid'.", (await CallJson(shop, "query", """{"entity":"Order","filters":[{"field":"Paid","op":"like","value":50}]}""")).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("refunds_issue", """{"orderId":"one","amount":20,"reason":"x"}""", "Argument 'orderId' must be a whole number; you sent text.")]
    [InlineData("refunds_issue", """{"orderId":1048,"amount":"a lot","reason":"x"}""", "Argument 'amount' must be a number; you sent text.")]
    [InlineData("refunds_issue", """{"orderId":10.5,"amount":20,"reason":"x"}""", "Argument 'orderId' must be a whole number without a decimal point, like 12; you sent a number.")]
    [InlineData("refunds_issue", """{"orderId":12.0,"amount":20,"reason":"x"}""", "Argument 'orderId' must be a whole number without a decimal point, like 12; you sent a number.")]
    [InlineData("refunds_issue", """{"orderId":null,"amount":20,"reason":"x"}""", "Argument 'orderId' must be a whole number; you sent nothing (null).")]
    [InlineData("refunds_issue", """{"orderId":1048,"amount":20,"reason":["x"]}""", "Argument 'reason' must be text; you sent an array.")]
    [InlineData("notes_typed", """{"count":1,"amount":1,"urgent":"yes","day":"2026-01-31","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","kind":"Added","more":{}}""", "Argument 'urgent' must be true or false; you sent text.")]
    [InlineData("notes_typed", """{"count":1,"amount":1,"urgent":true,"day":"tomorrow","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","kind":"Added","more":{}}""", "Argument 'day' must be a date as text, like 2026-01-31 or 2026-01-31T12:00:00Z; you sent text.")]
    [InlineData("notes_typed", """{"count":1,"amount":1,"urgent":true,"day":"2026-01-31","id":7,"kind":"Added","more":{}}""", "Argument 'id' must be an id as text, like 3f2504e0-4f89-11d3-9a0c-0305e82c3301; you sent a number.")]
    [InlineData("notes_typed", """{"count":1,"amount":1,"urgent":true,"day":"2026-01-31","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","kind":"Gone","more":{}}""", "Argument 'kind' must be one of its allowed names, as text; you sent text.")]
    [InlineData("notes_typed", """{"count":1,"amount":1,"urgent":true,"day":"2026-01-31","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","kind":"Added","more":"x"}""", "Argument 'more' has a value of the wrong shape.")]
    [InlineData("notes_typed", """{"count":1,"amount":1,"urgent":true,"day":"2026-01-31","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","kind":"Added","more":{"a":{"b":1}}}""", "Argument 'more' has a value of the wrong shape.")]
    [InlineData("notes_optional", """{"orderId":1,"kind":"Added","count":1,"day":"2026-01-31T12:00:00Z","tags":[],"numbers":[]}""", "Argument 'day' must be a date as text, like 2026-01-31; you sent text.")]
    [InlineData("notes_optional", """{"orderId":1,"kind":"Added","count":1,"day":"2026-01-31","tags":"a","numbers":[]}""", "Argument 'tags' must be an array; you sent text.")]
    [InlineData("notes_optional", """{"orderId":1,"kind":"Added","count":1,"day":"2026-01-31","tags":[1,{}],"numbers":[]}""", "Argument 'tags' has a value of the wrong shape.")]
    [InlineData("notes_optional", """{"orderId":1,"kind":"Added","count":1,"day":"2026-01-31","tags":[],"numbers":{"a":1}}""", "Argument 'numbers' has a value of the wrong shape.")]
    [InlineData("notes_optional", """{"orderId":1,"kind":"Added","count":1,"day":"2026-01-31","tags":[],"numbers":[],"times":null}""", "Argument 'times' must be a whole number; you sent nothing (null). Leave it out to use the default.")]
    [InlineData("notes_optional", """{"orderId":1,"kind":null,"count":1,"day":"2026-01-31","tags":[],"numbers":[]}""", "Argument 'kind' must be one of its allowed names, as text; you sent nothing (null).")]
    public async Task An_argument_of_the_wrong_type_is_named_with_what_is_expected(string tool, string arguments, string sentence)
    {
        await using var shop = NewShop();
        var error = (await CallJson(shop, tool, arguments)).GetProperty("error").GetString()!;

        Assert.Equal(sentence, error);
        NothingOfTheInsides(error);
        Assert.Equal(0, Suggestions(shop)); // nothing ran, nothing waits for people
    }

    [Fact]
    public async Task Arguments_of_the_right_types_propose_as_before()
    {
        await using var shop = NewShop();
        var ok = await CallJson(shop, "notes_typed", """{"count":1,"amount":1.5,"urgent":true,"day":"2026-01-31","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301","kind":"Added","more":{"a":"b"}}""");
        Assert.Equal("notes.typed would change nothing.", ok.GetProperty("error").GetString()); // every argument was read and the action ran: it writes nothing
        Assert.Equal("Pending", (await CallJson(shop, "refunds_issue", """{"orderId":1048,"amount":20,"reason":"x"}""")).GetProperty("status").GetString());
    }

    /// <summary>What the action's run reads, the check lets through: a number written as text, an enum by its number, null where null is allowed, a default left out.</summary>
    [Theory]
    [InlineData("""{"orderId":"1048","kind":"Added","count":1,"day":"2026-01-31","tags":["a"],"numbers":[1]}""")]
    [InlineData("""{"orderId":1048,"kind":1,"count":1,"day":"2026-01-31","tags":[],"numbers":[]}""")]
    [InlineData("""{"orderId":1048,"kind":"Added","count":null,"day":"2026-01-31","tags":[],"numbers":[]}""")]
    [InlineData("""{"orderId":1048,"kind":"Added","count":"3","day":"2026-01-31","tags":null,"numbers":null,"times":2}""")]
    public async Task What_the_run_can_read_is_not_refused(string arguments)
    {
        await using var shop = NewShop();
        // Every argument was read and the action ran: it writes nothing, and that is what is said.
        Assert.Equal("notes.optional would change nothing.", (await CallJson(shop, "notes_optional", arguments)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_number_written_as_text_still_proposes()
    {
        await using var shop = NewShop();
        Assert.Equal("Pending", (await CallJson(shop, "refunds_issue", """{"orderId":"1048","amount":"20","reason":"x"}""")).GetProperty("status").GetString());
    }

    /// <summary>Who is asking is answered before how it asked: a caller that is refused anyway is not told to fix its arguments.</summary>
    [Fact]
    public async Task A_refused_caller_gets_the_refusal_on_a_malformed_call()
    {
        await using var shop = new Shop(extra: s => s.AddMcpServer().WithVetoableTools(o =>
            o.ResolveSubject = _ => throw new VetoableForbiddenException("This token was issued for another agent.")));
        var error = (await CallJson(shop, "refunds_issue", """{"orderId":"one","amount":[],"reason":7}""")).GetProperty("error").GetString();
        Assert.Equal("This token was issued for another agent.", error);
        Assert.Equal("This token was issued for another agent.", (await CallJson(shop, "query", """{"entity":"Order","filters":"x"}""")).GetProperty("error").GetString());
    }

    // ---- enum values of the app's own rows ----

    [Fact]
    public async Task An_enum_value_of_a_row_is_its_name_a_sensitive_one_stays_masked_and_the_key_built_from_the_row_names_it()
    {
        await using var app = new RosterApp(s => s.AddMcpServer().WithVetoableTools());
        var tools = app.Services.GetRequiredService<VetoableToolset>().CreateTools();
        async Task<JsonElement> Ask(string tool, string json) => JsonSerializer.SerializeToElement(await tools.Single(t => t.Name == tool)
            .InvokeAsync(new AIFunctionArguments(JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone()))));

        var row = Assert.Single((await Ask("query", """{"entity":"Roster","filters":[{"field":"Grade","op":"eq","value":"Silver"}]}""")).EnumerateArray());
        Assert.Equal("Day", row.GetProperty("Shift").GetString());
        Assert.Equal("Silver", row.GetProperty("Grade").GetString());
        Assert.Equal("***", row.GetProperty("Clearance").GetString());
        Assert.DoesNotContain("Gold", row.GetRawText());

        // The key as the assistant builds it from the row (ExplainAgent.KeyOf): the names of the key's parts.
        var key = RecordKey.Join([row.GetProperty("Shift").GetString(), row.GetProperty("Desk").GetRawText()]);
        Assert.Equal("Day,1", key);
        var one = await Ask("get", $$"""{"entity":"Roster","key":"{{key}}"}""");
        Assert.Equal("Silver", one.GetProperty("Grade").GetString());
        Assert.Equal("***", one.GetProperty("Clearance").GetString());
        Assert.True(await app.Services.GetRequiredService<IRowScopeCheck>().CanSeeRowAsync(Principal.Human("jordan"), new RecordRef("Roster", key), default));

        var byName = Assert.Single((await Ask("query", """{"entity":"RosterByName","filters":[{"field":"Site","op":"eq","value":"ON"}]}""")).EnumerateArray());
        Assert.Equal("Day", byName.GetProperty("Shift").GetString());
        Assert.True(await app.Services.GetRequiredService<IRowScopeCheck>().CanSeeRowAsync(Principal.Human("jordan"), new RecordRef("RosterByName", "Day,1"), default));
    }

    /// <summary>What is not a mistake in the shape of the arguments keeps its answer: the app's own failure is told only as a failure.</summary>
    [Fact]
    public async Task What_fails_inside_the_action_is_still_told_only_as_a_failure()
    {
        await using var shop = NewShop();
        Assert.Equal(AgentView.GenericError, (await CallJson(shop, "orders_broken", """{"orderId":5}""")).GetProperty("error").GetString());
        Assert.Equal(AgentView.GenericError, (await CallJson(shop, "refunds_issue", """{"orderId":777,"amount":20,"reason":"x"}""")).GetProperty("error").GetString()); // no such order: the app's own exception
        Assert.Equal("Missing argument 'orderId'.", (await CallJson(shop, "refunds_issue", """{"amount":20,"reason":"x"}""")).GetProperty("error").GetString());
    }

    private static void NothingOfTheInsides(string error)
    {
        foreach (var inside in new[] { "Exception", "System.", "Vetoable.", "QueryFilter", "Int32", "Decimal", "Path:", "LineNumber", "JSON value", " at ", "SELECT", "Sam", "VIP" })
            Assert.DoesNotContain(inside, error, StringComparison.Ordinal);
    }

    // ---- 3. a refusal is an error for the MCP client; the assistant's path is the plain answer it always was ----

    [Fact]
    public async Task Called_as_the_assistant_calls_it_a_refusal_is_the_same_plain_answer()
    {
        await using var shop = NewShop();
        Assert.Equal("""{"error":"Not found."}""", (await CallJson(shop, "get", """{"entity":"Order","key":"999999"}""")).GetRawText());
        Assert.Equal("{\"error\":\"Unknown entity \\u0027Nope\\u0027.\"}", (await CallJson(shop, "query", """{"entity":"Nope"}""")).GetRawText()); // byte for byte what it was
    }

    // ---- 4. enums by name ----

    [Fact]
    public async Task Enums_are_names_in_describe_entity_and_in_the_diff()
    {
        await using var shop = NewShop();
        var order = await CallJson(shop, "describe_entity", """{"entity":"Order"}""");
        Assert.Equal("Integer", order.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Id").GetProperty("type").GetString());
        Assert.Equal("Decimal", order.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Paid").GetProperty("type").GetString());
        Assert.Equal("Many", order.GetProperty("relationships").EnumerateArray().Single(r => r.GetProperty("target").GetString() == "Refund").GetProperty("kind").GetString());

        var changes = (await CallJson(shop, "refunds_issue", """{"orderId":1048,"amount":20,"reason":"x"}""")).GetProperty("diff").GetProperty("changes").EnumerateArray().ToList();
        Assert.Equal("Added", changes.Single(c => c.GetProperty("entity").GetString() == "Refund").GetProperty("kind").GetString());
        Assert.Equal("Modified", changes.Single(c => c.GetProperty("entity").GetString() == "Order").GetProperty("kind").GetString());
    }

    // ---- 5. annotations ----

    [Fact]
    public async Task The_reading_tools_and_only_they_are_read_only_and_no_action_tool_is_destructive()
    {
        await using var shop = NewShop();
        var tools = shop.Services.GetServices<McpServerTool>().Select(t => t.ProtocolTool).ToList();

        Assert.Equal(VetoableToolset.ReadTools.Order(StringComparer.Ordinal),
            tools.Where(t => t.Annotations?.ReadOnlyHint == true).Select(t => t.Name).Order(StringComparer.Ordinal));
        var actions = tools.Where(t => !VetoableToolset.ReadTools.Contains(t.Name)).ToList();
        Assert.Contains(actions, t => t.Name == "refunds_issue");
        Assert.All(actions, t =>
        {
            Assert.False(t.Annotations!.ReadOnlyHint); // it writes a suggestion
            Assert.False(t.Annotations.DestructiveHint); // and only adds it: the app's data waits for people
            Assert.Null(t.Annotations.IdempotentHint); // twice is two suggestions: the default (false) is true
        });
    }

    // ---- 6. the app's description and Vetoable's sentence are two sentences ----

    [Theory]
    [InlineData("notes_plain", "PROPOSE: Add a note. Nothing changes until people approve it; you get a ChangeSet id and the diff.")]
    [InlineData("notes_stopped", "PROPOSE: Add a note. Nothing changes until people approve it; you get a ChangeSet id and the diff.")]
    [InlineData("notes_asked", "PROPOSE: Is the order late? Nothing changes until people approve it; you get a ChangeSet id and the diff.")]
    [InlineData("notes_silent", "PROPOSE: Nothing changes until people approve it; you get a ChangeSet id and the diff.")]
    [InlineData("notes_blank", "PROPOSE: Nothing changes until people approve it; you get a ChangeSet id and the diff.")]
    [InlineData("notes_quoted", "PROPOSE: Mark the order \"late.\" Nothing changes until people approve it; you get a ChangeSet id and the diff.")]
    [InlineData("notes_bracketed", "PROPOSE: Add a note (shown to approvers). Nothing changes until people approve it; you get a ChangeSet id and the diff.")]
    [InlineData("notes_listing", "PROPOSE: Add one of: Nothing changes until people approve it; you get a ChangeSet id and the diff.")]
    [InlineData("refunds_issue", "PROPOSE: Refund a customer for an order. Nothing changes until people approve it; you get a ChangeSet id and the diff.")]
    public async Task A_full_stop_is_added_to_the_description_only_when_it_has_none(string tool, string description)
    {
        await using var shop = NewShop();
        Assert.Equal(description, Tool(shop, tool).Description);
        Assert.Equal(description, shop.Services.GetServices<McpServerTool>().Single(t => t.ProtocolTool.Name == tool).ProtocolTool.Description);
    }
}
