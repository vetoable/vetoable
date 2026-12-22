using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Vetoable.Agent;

/// <summary>
/// A tool result as the model gets it (ADR 0020 §1): whole when it fits, else cut to fit with a note the model can act on. A
/// list (the result, or the largest list of a result object) keeps its first whole rows; anything else is cut at whole values
/// - a long text ends in "…", and "…" marks where items or fields were left out - so JSON stays JSON and no number, id or
/// short text is ever shown shortened as if it were the value. What was cut is said in one <c>vetoable_cut</c> object, which
/// never overwrites a field of the result. The full result stays in the run record beside it.
/// </summary>
internal static class ToolResultCap
{
    /// <summary>The key on a capped result's <see cref="FunctionResultContent"/> that keeps the full result for the run record.</summary>
    public const string FullResultKey = "vetoable.fullResult";

    /// <summary>The one property of a cut result that says what was cut.</summary>
    public const string CutKey = "vetoable_cut";

    /// <summary>Marks a text that was shortened, and where items or fields were left out.</summary>
    public const string Ellipsis = "…";

    /// <summary>A text shorter than this is never shortened (it could read as a real value): it is shown whole or left out.</summary>
    private const int MinCutText = 24;

    private static readonly JsonSerializerOptions Out = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The model's text and, when it was capped, the full result.</summary>
    public static (string Shown, string? Full) Apply(string json, int max)
    {
        if (max <= 0 || json.Length <= max) return (json, null);
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException) { return (Text(json, max), json); }
        if (node is JsonArray rows && Rows(rows, null, null, max) is { } r1) return (r1, json);
        if (node is JsonObject obj && obj.Where(p => p.Value is JsonArray).OrderByDescending(p => ((JsonArray)p.Value!).Count).FirstOrDefault() is { Key: { } name } largest
            && Rows((JsonArray)largest.Value!, obj, name, max) is { } r2) return (r2, json);
        return (Values(node, json.Length, max), json);
    }

    private static string Note(int shown, int total) => $"Showing the first {shown} of {total} rows; ask with a narrower query.";

    private static string Json(JsonNode? n) => n is null ? "null" : n.ToJsonString(Out);

    /// <summary>The first whole rows of a list that fit, with what was cut; null when not even one whole row fits.</summary>
    private static string? Rows(JsonArray list, JsonObject? root, string? name, int max)
    {
        var total = list.Count;
        for (var keep = total - 1; keep >= 1; keep = keep > 64 ? keep * 3 / 4 : keep - 1)
        {
            var cut = new JsonArray(list.Take(keep).Select(n => n?.DeepClone()).ToArray());
            var info = new JsonObject();
            if (name is not null) info["list"] = name;
            info["shown"] = keep;
            info["total"] = total;
            info["note"] = Note(keep, total);
            JsonObject result;
            if (root is null) result = new JsonObject { ["rows"] = cut };
            else
            {
                result = (JsonObject)root.DeepClone();
                result[name!] = cut;
            }
            result[CutKey] = info;
            var text = Json(result);
            if (text.Length <= max) return text;
        }
        return null;
    }

    /// <summary>The result cut at whole values to fit, with what was cut.</summary>
    private static string Values(JsonNode? node, int totalChars, int max)
    {
        for (var budget = max - 260; budget > 0; budget -= Math.Max(32, budget / 8))
        {
            var shrunk = Shrink(node, budget);
            JsonObject result = node switch
            {
                JsonObject when shrunk is JsonObject o => o,
                JsonArray => new JsonObject { ["rows"] = shrunk },
                _ => new JsonObject { ["value"] = shrunk },
            };
            var shownChars = Json(shrunk).Length;
            result[CutKey] = new JsonObject
            {
                ["shownCharacters"] = shownChars,
                ["totalCharacters"] = totalChars,
                ["note"] = $"Showing {shownChars} of {totalChars} characters, cut at whole values: a text ending in {Ellipsis} was shortened and " +
                           $"\"{Ellipsis}\" marks where items or fields were left out; ask with a narrower query.",
            };
            var text = Json(result);
            if (text.Length <= max) return text;
        }
        return Json(new JsonObject { [CutKey] = new JsonObject { ["totalCharacters"] = totalChars, ["note"] = "Too large to show any of it; ask with a narrower query." } });
    }

    /// <summary>The node within <paramref name="budget"/> characters, cut at whole values; null when nothing of it fits.</summary>
    private static JsonNode? Shrink(JsonNode? node, int budget)
    {
        if (Json(node).Length <= budget) return node?.DeepClone();
        switch (node)
        {
            case JsonValue v when v.TryGetValue<string>(out var s):
                return s.Length < MinCutText || budget < MinCutText ? null : CutText(s, budget);
            case JsonArray a:
            {
                var result = new JsonArray();
                var used = 2 + Ellipsis.Length + 3; // [] and the marker
                foreach (var item in a)
                {
                    var len = Json(item).Length + 1;
                    if (used + len <= budget) { result.Add(item?.DeepClone()); used += len; continue; }
                    if (budget - used - 1 > 0 && Shrink(item, budget - used - 1) is { } part) result.Add(part);
                    break;
                }
                result.Add(Ellipsis);
                return result;
            }
            case JsonObject o:
            {
                var result = new JsonObject();
                var used = 2 + Ellipsis.Length * 2 + 6; // {} and the marker
                foreach (var (key, value) in o)
                {
                    var head = Json(JsonValue.Create(key)).Length + 2;
                    var len = head + Json(value).Length;
                    if (used + len <= budget) { result[key] = value?.DeepClone(); used += len; continue; }
                    if (budget - used - head > 0 && Shrink(value, budget - used - head) is { } part) result[key] = part;
                    break;
                }
                result[Ellipsis] = Ellipsis;
                return result;
            }
            default:
                return null; // a number, true/false: whole or not at all
        }
    }

    /// <summary>A long text's start within the budget, at a word when one is near, ending in "…".</summary>
    private static string? CutText(string s, int budget)
    {
        for (var keep = Math.Min(s.Length - 1, budget - 2 - Ellipsis.Length); keep >= MinCutText / 2; keep -= Math.Max(1, keep / 10))
        {
            var k = keep;
            if (char.IsHighSurrogate(s[k - 1])) k--;
            var space = s.LastIndexOfAny([' ', '\n', '\t'], k - 1);
            if (space > k * 7 / 10) k = space;
            var cut = s[..k].TrimEnd() + Ellipsis;
            if (Json(JsonValue.Create(cut)).Length <= budget) return cut;
        }
        return null;
    }

    /// <summary>Text that is not JSON: its start, cut back to a separator, then "…" and the note.</summary>
    private static string Text(string text, int max)
    {
        var tail = $"\n[Showing the first {{0}} of {text.Length} characters; ask with a narrower query.]";
        var keep = Math.Max(0, Math.Min(text.Length, max - tail.Length - 8 - Ellipsis.Length));
        if (keep > 0 && char.IsHighSurrogate(text[keep - 1])) keep--;
        var sep = keep > 0 ? text.LastIndexOfAny([' ', '\n', '\t', ',', ';', '}', ']'], keep - 1) : -1;
        if (sep > keep / 2) keep = text[sep] is '}' or ']' or ',' or ';' ? sep + 1 : sep;
        return text[..keep] + Ellipsis + string.Format(System.Globalization.CultureInfo.InvariantCulture, tail, keep);
    }
}

/// <summary>
/// The history the model sees (ADR 0020 §2): the newest messages that fit, where an assistant message with tool calls and
/// the results of those calls are one unit - kept or dropped together. The latest unit is always kept.
/// </summary>
internal static class HistoryWindow
{
    public static IList<ChatMessage> Of(IList<ChatMessage> messages, int max)
    {
        if (max <= 0) return messages;
        var units = new List<List<ChatMessage>>();
        List<ChatMessage>? open = null;
        HashSet<string>? calls = null;
        foreach (var m in messages)
        {
            var results = m.Contents.OfType<FunctionResultContent>().Select(r => r.CallId).ToList();
            if (results.Count > 0 && open is not null && calls is not null && results.All(calls.Contains))
            {
                open.Add(m); // a result of the open unit's calls
                continue;
            }
            var made = m.Contents.OfType<FunctionCallContent>().Select(c => c.CallId).ToHashSet(StringComparer.Ordinal);
            open = [m];
            calls = made.Count > 0 ? made : null;
            if (results.Count > 0 && made.Count == 0) open = [m]; // a result without its call: a unit that is dropped first
            units.Add(open);
            if (made.Count == 0) { open = null; calls = null; }
        }
        // A result whose call is not in the same unit is never sent on its own.
        bool Valid(List<ChatMessage> u) => !(u[0].Contents.OfType<FunctionResultContent>().Any() && !u[0].Contents.OfType<FunctionCallContent>().Any());
        var kept = new List<List<ChatMessage>>();
        var count = 0;
        for (var i = units.Count - 1; i >= 0; i--)
        {
            var u = units[i];
            if (!Valid(u)) continue;
            if (kept.Count > 0 && count + u.Count > max) break;
            kept.Insert(0, u);
            count += u.Count;
        }
        return kept.SelectMany(u => u).ToList();
    }
}
