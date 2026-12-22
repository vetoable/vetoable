using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Agent.Tests;

/// <summary>ADR 0020 §1-2: a large tool result is capped with a note before it enters the history; the history the model sees never splits a call from its results.</summary>
public class ResultsAndHistoryTests
{
    private static string Rows(int n) => JsonSerializer.Serialize(Enumerable.Range(1, n).Select(i => new { id = i, name = $"Customer {i}", city = "Berlin" }));

    [Fact]
    public void A_result_that_fits_is_whole_and_nothing_is_kept_beside_it()
    {
        var json = Rows(3);
        Assert.Equal((json, (string?)null), ToolResultCap.Apply(json, 16_000));
    }

    private static JsonObject Cut(string shown) => JsonNode.Parse(shown)!.AsObject()[ToolResultCap.CutKey]!.AsObject();

    [Fact]
    public void A_list_keeps_its_first_rows_with_a_note_the_model_can_act_on()
    {
        var json = Rows(1000);
        var (shown, full) = ToolResultCap.Apply(json, 2_000);
        Assert.Equal(json, full);
        Assert.True(shown.Length <= 2_000);
        var o = JsonNode.Parse(shown)!.AsObject();
        var kept = o["rows"]!.AsArray().Count;
        Assert.True(kept is > 0 and < 1000);
        Assert.Equal(kept, (int)Cut(shown)["shown"]!);
        Assert.Equal(1000, (int)Cut(shown)["total"]!);
        Assert.Equal($"Showing the first {kept} of 1000 rows; ask with a narrower query.", (string)Cut(shown)["note"]!);
        Assert.Equal(1, (int)o["rows"]![0]!["id"]!); // the first rows, in order
        Assert.Equal(["rows", ToolResultCap.CutKey], o.Select(p => p.Key));
    }

    [Fact]
    public void An_object_keeps_its_other_fields_even_ones_named_like_the_note_and_cuts_its_largest_list()
    {
        var json = JsonSerializer.Serialize(new { entity = "Customer", total = 999, shown = "mine", note = "the tool's own", items = JsonNode.Parse(Rows(500)), next = "c2" });
        var (shown, _) = ToolResultCap.Apply(json, 1_500);
        var o = JsonNode.Parse(shown)!.AsObject();
        Assert.Equal("Customer", (string)o["entity"]!);
        Assert.Equal("c2", (string)o["next"]!);
        Assert.Equal(999, (int)o["total"]!); // the result's own fields are never overwritten by what was cut
        Assert.Equal("mine", (string)o["shown"]!);
        Assert.Equal("the tool's own", (string)o["note"]!);
        Assert.True(o["items"]!.AsArray().Count < 500);
        Assert.Equal("items", (string)Cut(shown)["list"]!);
        Assert.Equal(500, (int)Cut(shown)["total"]!);
        Assert.Contains("ask with a narrower query", (string)Cut(shown)["note"]!);
    }

    /// <summary>
    /// Every value shown is the original at the same place, or a long text cut and marked with "…"; a number, an id or a short
    /// text is whole or absent - never shortened into another plausible value.
    /// </summary>
    private static void Honest(JsonNode? original, JsonNode? shown, string path = "$")
    {
        switch (shown)
        {
            case JsonObject o:
                var src = Assert.IsType<JsonObject>(original);
                foreach (var (k, v) in o)
                {
                    if (k == ToolResultCap.CutKey && path == "$") continue;
                    if (k == ToolResultCap.Ellipsis) { Assert.Equal(ToolResultCap.Ellipsis, (string)v!); continue; }
                    Assert.True(src.ContainsKey(k), $"{path}.{k} is not in the result");
                    Honest(src[k], v, $"{path}.{k}");
                }
                if (src.Any(p => !o.ContainsKey(p.Key))) Assert.True(o.ContainsKey(ToolResultCap.Ellipsis), $"{path}: fields left out without the marker");
                break;
            case JsonArray a:
                var arr = Assert.IsType<JsonArray>(original);
                for (var i = 0; i < a.Count; i++)
                {
                    if (i == a.Count - 1 && Text(a[i]) == ToolResultCap.Ellipsis && (arr.Count <= i || Text(arr[i]) != ToolResultCap.Ellipsis)) continue;
                    Honest(arr[i], a[i], $"{path}[{i}]");
                }
                if (a.Count < arr.Count || (a.Count == arr.Count && Json(a[^1]) != Json(arr[^1])))
                    Assert.True(a.Count > 0 && (Text(a[^1])?.EndsWith(ToolResultCap.Ellipsis) == true || a[^1] is JsonArray or JsonObject), $"{path}: items left out without the marker");
                break;
            default:
                if (Json(shown) == Json(original)) return;
                var cut = shown!.GetValue<string>();
                var whole = original!.GetValue<string>();
                Assert.True(whole.Length >= 24, $"{path}: the short text '{whole}' was shortened to '{cut}'");
                Assert.EndsWith(ToolResultCap.Ellipsis, cut);
                Assert.StartsWith(cut[..^1].TrimEnd(), whole);
                break;
        }
    }

    private static string Json(JsonNode? n) => n?.ToJsonString() ?? "null";
    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;

    [Fact]
    public void A_result_that_is_not_a_list_is_cut_at_whole_values_stays_json_and_never_shows_a_shortened_number_or_id()
    {
        var long1 = string.Join(" ", Enumerable.Range(0, 400).Select(i => $"word{i}"));
        var json = JsonSerializer.Serialize(new
        {
            account = "1234567890123",
            amount = 1234567.89m,
            phone = "12345",
            description = long1,
            nested = new { matrix = Enumerable.Range(0, 30).Select(r => Enumerable.Range(0, 30).Select(c => 100000 + r * 30 + c).ToArray()).ToArray(), code = "AB-77812" },
            tail = "end",
        });
        var original = JsonNode.Parse(json);
        for (var max = 280; max < json.Length; max += 37)
        {
            var (shown, full) = ToolResultCap.Apply(json, max);
            Assert.Equal(json, full);
            Assert.True(shown.Length <= max, $"{shown.Length} > {max}");
            var o = JsonNode.Parse(shown)!.AsObject(); // still JSON
            Honest(original, o);
            Assert.Equal((int)Cut(shown)["totalCharacters"]!, json.Length);
            Assert.Contains("ask with a narrower query", (string)Cut(shown)["note"]!);
        }
        // Where something was left out, "…" says so.
        var (small, _) = ToolResultCap.Apply(json, 900);
        Assert.Contains("\"…\"", small);
    }

    [Fact]
    public void At_every_size_an_id_or_code_is_whole_or_absent_never_a_shorter_plausible_value()
    {
        var json = JsonSerializer.Serialize(new
        {
            name = "Sam",
            account = "1234567890123",
            code = "AB-7781234567-XYZ-0001",
            amount = 12345678,
            body = string.Join(" ", Enumerable.Range(0, 200).Select(i => $"w{i}")),
        });
        var original = JsonNode.Parse(json);
        for (var max = 270; max < json.Length; max++)
        {
            var (shown, _) = ToolResultCap.Apply(json, max);
            Assert.True(shown.Length <= max);
            Honest(original, JsonNode.Parse(shown));
        }
    }

    [Fact]
    public void A_huge_single_text_stays_json_and_ends_in_the_marker()
    {
        var text = string.Join(" ", Enumerable.Repeat("lorem ipsum", 2000));
        for (var max = 990; max <= 1_002; max++)
        {
            var (shown, full) = ToolResultCap.Apply(JsonSerializer.Serialize(text), max);
            Assert.NotNull(full);
            Assert.True(shown.Length <= max);
            var value = (string)JsonNode.Parse(shown)!["value"]!;
            Assert.EndsWith("…", value);
            Assert.StartsWith(value[..^1], text);
            Assert.Matches(@"(lorem|ipsum)…$", value); // a word is never cut in half
        }
    }

    [Fact]
    public void A_list_whose_first_row_alone_is_too_big_is_cut_at_whole_values_too()
    {
        var json = JsonSerializer.Serialize(new[] { new { id = 77123, body = string.Join(" ", Enumerable.Repeat("text", 3000)) }, new { id = 2, body = "x" } });
        var (shown, _) = ToolResultCap.Apply(json, 1_000);
        Assert.True(shown.Length <= 1_000);
        Honest(JsonNode.Parse(json), JsonNode.Parse(shown)!["rows"]);
        Assert.Equal(77123, (int)JsonNode.Parse(shown)!["rows"]![0]!["id"]!);
    }

    [Fact]
    public void Text_that_is_not_json_is_cut_back_to_a_separator_and_marked()
    {
        var text = string.Join(",", Enumerable.Repeat("1234567", 3000));
        var (plain, full) = ToolResultCap.Apply(text, 500);
        Assert.Equal(text, full);
        Assert.True(plain.Length <= 500);
        Assert.Matches(@"…\n\[Showing the first \d+ of 23999 characters; ask with a narrower query\.\]$", plain);
        var head = plain[..plain.IndexOf('…')];
        Assert.All(head.Split(',', StringSplitOptions.RemoveEmptyEntries), n => Assert.Equal("1234567", n)); // no number cut short
    }

    // ---- the history window

    private static ChatMessage User(string t) => new(ChatRole.User, t);
    private static ChatMessage Calls(params string[] ids) => new(ChatRole.Assistant, ids.Select(id => (AIContent)new FunctionCallContent(id, "query")).ToList());
    private static ChatMessage Result(string id) => new(ChatRole.Tool, [new FunctionResultContent(id, "{}")]);

    /// <summary>Every result has its call in the window, and every call its results.</summary>
    private static void Whole(IList<ChatMessage> window)
    {
        var calls = window.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.CallId).ToHashSet();
        var results = window.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.CallId).ToHashSet();
        Assert.Equal(calls.OrderBy(x => x), results.OrderBy(x => x));
        Assert.NotEqual(ChatRole.Tool, window[0].Role);
    }

    [Fact]
    public void The_window_drops_whole_units_never_a_call_without_its_results()
    {
        var history = new List<ChatMessage> { User("hi") };
        for (var i = 0; i < 10; i++) history.AddRange([Calls($"a{i}", $"b{i}"), Result($"a{i}"), Result($"b{i}"), new ChatMessage(ChatRole.Assistant, $"step {i}")]);
        history.Add(User("and now?"));
        for (var max = 1; max <= history.Count; max++)
        {
            var window = HistoryWindow.Of(history, max);
            Whole(window);
            Assert.Equal("and now?", window[^1].Text); // the newest is always there
            Assert.True(window.Count <= Math.Max(max, 1));
            Assert.Equal(history.Skip(history.Count - window.Count), window); // the newest, in order
        }
        Assert.Equal(history, HistoryWindow.Of(history, 1000)); // all of it, when it fits
    }

    [Fact]
    public void The_latest_unit_is_kept_even_when_it_alone_is_larger_than_the_window()
    {
        var history = new List<ChatMessage> { User("x"), Calls("a", "b", "c"), Result("a"), Result("b"), Result("c") };
        var window = HistoryWindow.Of(history, 2);
        Assert.Equal(4, window.Count);
        Whole(window);
    }

    [Fact]
    public void A_result_without_its_call_is_never_sent()
    {
        var history = new List<ChatMessage> { Result("lost"), User("hi"), Calls("a"), Result("a"), User("more") };
        var window = HistoryWindow.Of(history, 5); // room for all of it, but the first result has no call
        Assert.DoesNotContain(window.SelectMany(m => m.Contents).OfType<FunctionResultContent>(), r => r.CallId == "lost");
        Whole(window);
    }

    // ---- in the loop

    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    [Fact]
    public async Task In_a_run_the_model_gets_the_capped_result_the_step_says_so_and_the_full_one_is_kept()
    {
        var chat = new ScriptedChat(_ => ScriptedChat.Call("query", new { entity = "Order" }), _ => ScriptedChat.Say("done"));
        await using var shop = new Shop(autoApply: false, extra: s => s.AddSingleton<IChatClient>(chat).AddVetoableAgent());
        var agent = shop.Services.GetRequiredService<VetoableAgent>();
        var request = new AgentRunRequest(Jordan, [User("list orders")]) { Limits = new AgentLimits { MaxToolResultChars = 120 } };
        var steps = new List<AgentStep>();
        await foreach (var s in agent.RunAsync(request)) steps.Add(s);

        var step = steps.Single(s => s.Kind == AgentStepKind.ToolResult);
        Assert.NotNull(step.FullJson);
        Assert.True(step.Json!.Length <= 120);
        Assert.Contains("ask with a narrower query", step.Json);
        // What the model got next is the capped text, marker and all; the full result sits beside it, never sent.
        var sent = chat.Calls[1].SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
        Assert.Contains("ask with a narrower query", JsonSerializer.Serialize(sent.Result));
        var stored = request.Conversation.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
        Assert.Equal(step.FullJson, stored.AdditionalProperties![ToolResultCap.FullResultKey]);
        // The run record, stored and read back, shows what the model got and says the full one is kept - which it is.
        var store = shop.Services.GetRequiredService<IAgentConversationStore>();
        Assert.True(await store.TrySaveAsync(new AgentConversation { Id = "r", Principal = Jordan, Messages = request.Conversation.ToList() }, 0, default));
        var back = (await store.GetAsync("r", default))!;
        var shown = AgentRunSteps.Of(back).Single(s => s.Kind == AgentRunStep.ResultKind);
        Assert.Contains("ask with a narrower query", shown.Result);
        Assert.True(shown.FullResultStored);
        var kept = back.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().AdditionalProperties![ToolResultCap.FullResultKey];
        Assert.Equal(step.FullJson, kept is JsonElement je ? je.GetString() : kept?.ToString());
    }

    [Fact]
    public async Task In_a_run_the_model_sees_a_window_that_never_splits_a_call_from_its_results()
    {
        var chat = new ScriptedChat(
            _ => ScriptedChat.Call("query", new { entity = "Order" }),
            _ => ScriptedChat.Call("query", new { entity = "Customer" }),
            _ => ScriptedChat.Call("query", new { entity = "Order" }),
            _ => ScriptedChat.Say("done"));
        await using var shop = new Shop(autoApply: false, extra: s => s.AddSingleton<IChatClient>(chat).AddVetoableAgent());
        var agent = shop.Services.GetRequiredService<VetoableAgent>();
        var request = new AgentRunRequest(Jordan, [User("look around")]) { Limits = new AgentLimits { MaxHistoryMessages = 3 } };
        await foreach (var _ in agent.RunAsync(request)) { }
        foreach (var call in chat.Calls) Whole(call.Skip(1).ToList()); // after the system message
        Assert.All(AgentRunSteps.Of(new AgentConversation { Id = "r", Principal = Jordan, Messages = request.Conversation.ToList() }), s => Assert.False(s.FullResultStored));
        Assert.True(chat.Calls[^1].Count - 1 <= 3, "the last call saw a window, not the whole history");
        Assert.Equal(8, request.Conversation.Count); // the stored conversation is whole
    }
}
