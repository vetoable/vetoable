using System.Text.Json;

namespace Vetoable.Core.Tests;

/// <summary>A method a vetoable.json action may name: the app's own, one overload.</summary>
public sealed class JsonNamedService
{
    public Task Close(int id) => Task.CompletedTask;
    public Task Move(int id) => Task.CompletedTask;
    public Task Move(int id, string to) => Task.CompletedTask;
}

/// <summary>
/// ADR 0011 §4, ADR 0016 §5: vetoable.json and attributes say one thing or nothing; money has one type and an ISO currency; an
/// action names one public method of the app's own code; the file is forgiving to read (comments, trailing commas) and strict
/// about unknown names.
/// </summary>
public class VetoableJsonRulesTests
{
    [Fact]
    public void A_fact_said_once_or_twice_the_same_way_holds_and_said_differently_stops_startup()
    {
        Assert.Equal("a", VetoableJson.Merge("x", "a", null));
        Assert.Equal("b", VetoableJson.Merge("x", null, "b"));
        Assert.Equal("a", VetoableJson.Merge("x", "a", "a"));
        Assert.Null(VetoableJson.Merge<string>("x", null, null));
        Assert.Throws<InvalidOperationException>(() => VetoableJson.Merge("x", "a", "b"));

        Assert.True(VetoableJson.Flag("x", true, null));
        Assert.True(VetoableJson.Flag("x", false, true));
        Assert.False(VetoableJson.Flag("x", false, false));
        Assert.False(VetoableJson.Flag("x", false, null));
        Assert.True(VetoableJson.Flag("x", true, true));
        Assert.Throws<InvalidOperationException>(() => VetoableJson.Flag("x", true, false));
    }

    [Fact]
    public void Money_has_one_type_and_a_currency_only_on_money_as_three_capital_letters()
    {
        Assert.Equal((false, (string?)null), VetoableJson.Money("f", null, null, null));
        Assert.Equal((true, (string?)null), VetoableJson.Money("f", new MoneyAttribute(), null, null));
        Assert.Equal((true, (string?)null), VetoableJson.Money("f", null, "money", null));
        Assert.Equal((true, "EUR"), VetoableJson.Money("f", new MoneyAttribute { Currency = "EUR" }, "money", null));
        Assert.Equal((true, "CAD"), VetoableJson.Money("f", null, "money", "CAD"));
        Assert.Throws<InvalidOperationException>(() => VetoableJson.Money("f", null, "decimal", null));
        Assert.Throws<InvalidOperationException>(() => VetoableJson.Money("f", null, null, "USD"));
        Assert.Throws<InvalidOperationException>(() => VetoableJson.Money("f", new MoneyAttribute { Currency = "EUR" }, null, "USD"));
        foreach (var bad in new[] { "US", "USDX", "usd", "U5D" })
            Assert.Throws<InvalidOperationException>(() => VetoableJson.Money("f", null, "money", bad));
    }

    [Fact]
    public void An_action_names_exactly_one_public_method_of_the_apps_own_code()
    {
        var (type, method) = VetoableJson.ResolveMethod("tickets.close", typeof(JsonNamedService).FullName + ".Close");
        Assert.Equal((typeof(JsonNamedService), "Close"), (type, method.Name));
        foreach (var path in new[]
                 {
                     "Close", ".Close", typeof(JsonNamedService).FullName + ".Move", typeof(JsonNamedService).FullName + ".Nope",
                     "Nowhere.Service.Close", "System.String.Trim", "Microsoft.Extensions.Logging.LoggerFactory.Dispose",
                     typeof(ChangeSetService).FullName + ".ApplyAsync", typeof(VetoableJson).FullName + ".Field",
                 })
            Assert.Throws<InvalidOperationException>(() => VetoableJson.ResolveMethod("a", path));
    }

    /// <summary>ADR 0034: the types that moved to Vetoable.Evidence, and its writer, are Vetoable's own code as much as the core's.</summary>
    [Theory]
    [InlineData("Vetoable.ChangeSetService.ApplyAsync")]
    [InlineData("Vetoable.EvidenceTableWriter.InsertAsync")]
    [InlineData("Vetoable.EvidenceTableWriter.TryUpdateAsync")]
    [InlineData("Vetoable.ChangeSet.ToString")]
    [InlineData("Vetoable.Diff.ToString")]
    public void An_action_cannot_name_a_method_of_vetoable_itself_whichever_assembly_holds_it(string path)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => VetoableJson.ResolveMethod("tickets.helper", path));
        Assert.Equal($"vetoable.json action 'tickets.helper': '{path}' is not a method of the app; name one of your own classes.", ex.Message);
    }

    [Fact]
    public void The_file_allows_comments_and_trailing_commas_and_refuses_an_unknown_name()
    {
        var json = VetoableJson.Parse("""
            {
              // ours
              "entities": { "Order": { "fields": { "Paid": { "type": "money", "currency": "EUR", }, }, }, },
              "actions": { "orders.hold": { "category": "Money" } },
            }
            """);
        Assert.Equal("EUR", json.Field("Order", "Paid")!.Currency);
        Assert.Null(json.Field("Order", "Nope"));
        Assert.Null(json.Field("Nope", "Paid"));
        Assert.Equal(ActionCategory.Money, json.Actions["orders.hold"].Category);
        Assert.Throws<JsonException>(() => VetoableJson.Parse("""{ "entities": { "Order": { "feilds": {} } } }"""));
        Assert.Empty(VetoableJson.Parse("null").Entities);
    }

    [Theory]
    // a key of an entity, of a field, of an action, of an agent, of an argument, and one at the top of the file
    [InlineData("""{ "entities": { "Order": { "feilds": {} } } }""", """vetoable.json, line 1: "feilds" under "entities.Order" is not a key Vetoable knows. Did you mean "fields"?""")]
    [InlineData("{\n  \"entities\": {\n    \"Order\": { \"fields\": { \"Paid\": { \"sensitiv\": true } } }\n  }\n}", """vetoable.json, line 3: "sensitiv" under "entities.Order.fields.Paid" is not a key Vetoable knows. Did you mean "sensitive"?""")]
    [InlineData("""{ "actions": { "orders.hold": { "requireApproval": 2 } } }""", """vetoable.json, line 1: "requireApproval" under "actions.orders.hold" is not a key Vetoable knows. Did you mean "requiresApproval"?""")]
    [InlineData("""{ "actions": { "orders.hold": { "arguments": { "amount": { "curency": "USD" } } } } }""", """vetoable.json, line 1: "curency" under "actions.orders.hold.arguments.amount" is not a key Vetoable knows. Did you mean "currency"?""")]
    [InlineData("""{ "agents": { "agent:a": { "action": [] } } }""", """vetoable.json, line 1: "action" under "agents.agent:a" is not a key Vetoable knows. Did you mean "actions"?""")]
    [InlineData("""{ "entites": {} }""", """vetoable.json, line 1: "entites" at the top of the file is not a key Vetoable knows. Did you mean "entities"?""")]
    [InlineData("""{ "entities": { "Order": { "raedOnly": true } } }""", """Did you mean "readOnly"?""")] // two letters swapped
    // nothing near: the keys that stand there are listed, and no key is guessed
    [InlineData("""{ "entities": { "Order": { "colour": "red" } } }""", """vetoable.json, line 1: "colour" under "entities.Order" is not a key Vetoable knows. The keys there are: description, displayField, eventType, fields, hidden, readOnly, source.""")]
    public void A_misspelled_key_is_said_in_a_sentence_with_the_file_the_key_and_the_nearest_key(string json, string said)
    {
        var ex = Assert.Throws<JsonException>(() => VetoableJson.Parse(json));
        Assert.Contains(said, ex.Message);
        Assert.EndsWith("A misspelled key is an error, so that a rule is never ignored silently.", ex.Message);
        Assert.DoesNotContain(".NET", ex.Message);      // not the serializer's message
        Assert.DoesNotContain("Vetoable.VetoableJson", ex.Message);
        Assert.NotNull(ex.InnerException);               // which stays in the log for whoever wants it
    }

    [Fact]
    public void The_line_and_the_key_are_of_the_same_mistake_when_a_file_has_two()
    {
        // A value of the wrong kind on line 3 and a misspelled key on line 6: the first one is said, with its own line and its own words.
        var wrongKindFirst = "{\n  \"entities\": {\n    \"Order\": { \"hidden\": \"yes\" },\n    \"Refund\": {\n      // ours\n      \"readOnyl\": true\n    }\n  }\n}";
        var first = Assert.Throws<JsonException>(() => VetoableJson.Parse(wrongKindFirst)).Message;
        Assert.StartsWith("vetoable.json, line 3: the value at \"entities.Order.hidden\" is not of the kind its key takes", first);
        Assert.DoesNotContain("readOnyl", first);

        // The other way round: the key on line 3, the wrong value on line 6.
        var keyFirst = "{\n  \"entities\": {\n    \"Order\": { \"readOnyl\": true },\n    \"Refund\": {\n      // ours\n      \"hidden\": \"yes\"\n    }\n  }\n}";
        Assert.StartsWith("vetoable.json, line 3: \"readOnyl\" under \"entities.Order\" is not a key Vetoable knows.", Assert.Throws<JsonException>(() => VetoableJson.Parse(keyFirst)).Message);

        // The key's line is where the key is written, whatever stands before it: comments, and an action whose name has dots in it.
        var deep = "{\n  // rules\n  \"actions\": {\n    \"orders.hold\": {\n      \"description\": \"Hold\",\n\n      \"requireApproval\": 2\n    }\n  }\n}";
        Assert.StartsWith("vetoable.json, line 7: \"requireApproval\" under \"actions.orders.hold\" is not a key Vetoable knows. Did you mean \"requiresApproval\"?", Assert.Throws<JsonException>(() => VetoableJson.Parse(deep)).Message);
    }

    [Fact]
    public void What_else_cannot_be_read_is_a_sentence_too_and_names_the_file_it_was_read_from()
    {
        var notJson = Assert.Throws<JsonException>(() => VetoableJson.Parse("{ \"entities\": { \"Order\": { } "));
        Assert.Equal("vetoable.json, line 1: this is not valid JSON (a missing comma, quote or bracket near that line). Nothing in the file was read.", notJson.Message);
        var wrongKind = Assert.Throws<JsonException>(() => VetoableJson.Parse("""{ "entities": { "Order": { "hidden": "yes" } } }"""));
        Assert.Equal("vetoable.json, line 1: the value at \"entities.Order.hidden\" is not of the kind its key takes (a text where true or false is expected, a list where an object is expected). See docs/reference/vetoable-json.md.", wrongKind.Message);

        var path = Path.Combine(Path.GetTempPath(), $"vetoable.{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{\n  // ours\n  \"htpRead\": []\n}");
        try
        {
            var ex = Assert.Throws<JsonException>(() => VetoableJson.Load(path));
            Assert.StartsWith($"{Path.GetFileName(path)}, line 3: \"htpRead\" at the top of the file is not a key Vetoable knows. Did you mean \"httpRead\"?", ex.Message);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), ex.Message); // the file's name, not where it lies on this machine
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Written_back_it_is_indented_without_empty_values_and_reads_the_same()
    {
        var json = new VetoableJson { Entities = { ["Order"] = new VetoableJson.JsonEntity { Fields = { ["Paid"] = new VetoableJson.JsonField { Sensitive = true } } } } };
        var text = VetoableJson.Write(json);
        Assert.Contains("\n", text);
        Assert.DoesNotContain("null", text);
        Assert.DoesNotContain("readOnly", text);
        Assert.True(VetoableJson.Parse(text).Field("Order", "Paid")!.Sensitive);

        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(dir, "vetoable.json");
            Assert.Null(VetoableJson.Load(path));
            File.WriteAllText(path, text);
            Assert.True(VetoableJson.Load(path)!.Field("Order", "Paid")!.Sensitive);
        }
        finally { Directory.Delete(dir, true); }
    }
}
