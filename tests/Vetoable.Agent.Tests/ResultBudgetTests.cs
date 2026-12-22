using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Vetoable.Agent.Tests;

/// <summary>
/// ADR 0020 §1-2, the budget side: a capped result uses the room it has - as many whole rows as fit, one more would not - and is
/// never longer than the cap; a text is never split inside a character; the history keeps as many whole units as fit.
/// </summary>
public class ResultBudgetTests
{
    private static string RowsJson(int n) => JsonSerializer.Serialize(Enumerable.Range(1, n).Select(i => new { id = i, name = $"Customer {i}" }));

    /// <summary>The text the cap writes for the first <paramref name="keep"/> rows: the documented shape (rows, then vetoable_cut).</summary>
    private static int LengthWith(JsonArray all, int keep, JsonObject? root = null, string? list = null)
    {
        var cut = new JsonObject();
        if (list is not null) cut["list"] = list;
        cut["shown"] = keep;
        cut["total"] = all.Count;
        cut["note"] = $"Showing the first {keep} of {all.Count} rows; ask with a narrower query.";
        var result = root is null ? new JsonObject { ["rows"] = new JsonArray(all.Take(keep).Select(n => n!.DeepClone()).ToArray()) } : (JsonObject)root.DeepClone();
        if (list is not null) result[list] = new JsonArray(all.Take(keep).Select(n => n!.DeepClone()).ToArray());
        result[ToolResultCap.CutKey] = cut;
        return result.ToJsonString().Length;
    }

    [Fact]
    public void A_result_exactly_at_the_cap_is_whole_and_one_character_over_is_cut()
    {
        var json = RowsJson(20);
        Assert.Equal((json, (string?)null), ToolResultCap.Apply(json, json.Length));
        Assert.Equal((json, (string?)null), ToolResultCap.Apply(json, 0));
        Assert.Equal((json, (string?)null), ToolResultCap.Apply(json, -1));
        Assert.Equal(json, ToolResultCap.Apply(json, json.Length - 1).Full);
    }

    [Fact]
    public void A_list_keeps_as_many_first_rows_as_fit_and_one_more_would_not()
    {
        var json = RowsJson(40);
        var all = JsonNode.Parse(json)!.AsArray();
        var seen = new HashSet<int>();
        for (var max = LengthWith(all, 1); max < json.Length; max += 7)
        {
            var (shown, _) = ToolResultCap.Apply(json, max);
            var keep = JsonNode.Parse(shown)!["rows"]!.AsArray().Count;
            Assert.True(shown.Length <= max);
            Assert.Equal(LengthWith(all, keep), shown.Length);
            Assert.True(LengthWith(all, keep + 1) > max, $"{keep + 1} rows fit in {max}");
            seen.Add(keep);
        }
        Assert.Contains(1, seen);
        Assert.True(seen.Count > 20);
    }

    [Fact]
    public void In_an_object_the_list_with_most_rows_is_cut_and_as_little_as_needed()
    {
        var root = new JsonObject { ["few"] = JsonNode.Parse(RowsJson(3)), ["entity"] = "Customer", ["many"] = JsonNode.Parse(RowsJson(30)) };
        var json = root.ToJsonString();
        var many = root["many"]!.AsArray();
        for (var max = 600; max < json.Length; max += 50)
        {
            var (shown, _) = ToolResultCap.Apply(json, max);
            var o = JsonNode.Parse(shown)!.AsObject();
            var keep = o["many"]!.AsArray().Count;
            Assert.Equal(3, o["few"]!.AsArray().Count);
            Assert.Equal("many", (string)o[ToolResultCap.CutKey]!["list"]!);
            Assert.True(LengthWith(many, keep + 1, root, "many") > max);
        }
    }

    [Fact]
    public void When_not_even_the_note_fits_the_result_says_only_that_it_was_too_large()
    {
        var json = JsonSerializer.Serialize(new { body = string.Join(" ", Enumerable.Repeat("word", 400)) });
        var (shown, full) = ToolResultCap.Apply(json, 100);
        Assert.Equal(json, full);
        Assert.Equal("{\"vetoable_cut\":{\"totalCharacters\":" + json.Length + ",\"note\":\"Too large to show any of it; ask with a narrower query.\"}}", shown);
    }

    [Fact]
    public void A_cut_value_uses_most_of_its_room()
    {
        var json = JsonSerializer.Serialize(new { body = string.Join(" ", Enumerable.Repeat("word", 2000)) });
        foreach (var max in new[] { 400, 1_000, 4_000 })
        {
            var (shown, _) = ToolResultCap.Apply(json, max);
            Assert.InRange(shown.Length, max * 3 / 4, max);
        }
    }

    [Theory]
    [InlineData(600)]
    [InlineData(601)]
    [InlineData(602)]
    [InlineData(1_777)]
    public void A_long_text_value_without_spaces_is_never_cut_inside_a_character(int max)
    {
        var json = JsonSerializer.Serialize(new { body = string.Concat(Enumerable.Repeat("😀", 1000)) }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var (shown, _) = ToolResultCap.Apply(json, max);
        Assert.True(shown.Length <= max);
        var body = (string)JsonNode.Parse(shown)!["body"]!;
        Assert.EndsWith(ToolResultCap.Ellipsis, body);
        var head = body[..^1];
        Assert.True(head.Length > 0 && head.Length % 2 == 0 && !char.IsHighSurrogate(head[^1]), head);
    }

    private static string Note(int keep, int total) => $"\n[Showing the first {keep} of {total} characters; ask with a narrower query.]";

    [Theory]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(1_000)]
    public void Text_that_is_not_json_without_separators_fills_its_room(int max)
    {
        var text = new string('x', 5_000);
        var (shown, full) = ToolResultCap.Apply(text, max);
        Assert.Equal(text, full);
        var keep = shown.IndexOf(ToolResultCap.Ellipsis, StringComparison.Ordinal);
        Assert.Equal(new string('x', keep) + ToolResultCap.Ellipsis + Note(keep, 5_000), shown);
        Assert.InRange(shown.Length, max - 12, max);
    }

    [Fact]
    public void Text_is_cut_after_a_closing_mark_or_before_a_space_but_not_back_to_its_start()
    {
        var closing = string.Concat(Enumerable.Repeat("{\"a\":1}", 300));
        var (a, _) = ToolResultCap.Apply(closing + "!", 300);
        Assert.EndsWith("}" + ToolResultCap.Ellipsis, a[..(a.IndexOf(ToolResultCap.Ellipsis, StringComparison.Ordinal) + 1)]);

        var words = string.Join(" ", Enumerable.Repeat("abcdefg", 300));
        var (b, _) = ToolResultCap.Apply(words, 300);
        var head = b[..b.IndexOf(ToolResultCap.Ellipsis, StringComparison.Ordinal)];
        Assert.EndsWith("abcdefg", head);
        Assert.StartsWith(head, words);

        var early = "ab cd" + new string('y', 5_000);
        var (c, _) = ToolResultCap.Apply(early, 300);
        Assert.True(c.IndexOf(ToolResultCap.Ellipsis, StringComparison.Ordinal) > 100); // a space near the start is not a place to cut
    }

    [Theory]
    [InlineData(250)]
    [InlineData(251)]
    public void Text_that_is_not_json_is_never_cut_inside_a_character(int max)
    {
        var text = string.Concat(Enumerable.Repeat("😀", 3_000));
        var (shown, _) = ToolResultCap.Apply(text, max);
        var head = shown[..shown.IndexOf(ToolResultCap.Ellipsis, StringComparison.Ordinal)];
        Assert.True(head.Length % 2 == 0 && (head.Length == 0 || !char.IsHighSurrogate(head[^1])));
        Assert.True(shown.Length <= max);
    }

    private static ChatMessage User(string t) => new(ChatRole.User, t);
    private static ChatMessage Calls(string id) => new(ChatRole.Assistant, [new FunctionCallContent(id, "query")]);
    private static ChatMessage Result(string id) => new(ChatRole.Tool, [new FunctionResultContent(id, "{}")]);

    [Fact]
    public void The_window_keeps_the_newest_units_that_fit_exactly()
    {
        IList<ChatMessage> history = [User("a"), Calls("1"), Result("1"), User("b"), Calls("2"), Result("2"), User("c")];
        Assert.Same(history, HistoryWindow.Of(history, 0));
        Assert.Equal(["c"], HistoryWindow.Of(history, 1).Select(m => m.Text));
        Assert.Equal(3, HistoryWindow.Of(history, 3).Count);   // the call with its result, and "c"
        Assert.Equal(4, HistoryWindow.Of(history, 4).Count);   // and "b"
        Assert.Equal(4, HistoryWindow.Of(history, 5).Count);   // the next unit (two messages) does not fit
        Assert.Equal(6, HistoryWindow.Of(history, 6).Count);
        Assert.Equal(7, HistoryWindow.Of(history, 7).Count);
        Assert.Equal(7, HistoryWindow.Of(history, 100).Count);
    }
}
