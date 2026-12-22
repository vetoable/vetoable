using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Vetoable.Agent;

/// <summary>
/// One step of a run as people read it (ADR 0016 §6): a message, a tool call with its arguments, exactly what the agent got
/// back, a tool's refusal, a change it proposed. Fields that do not apply to a kind are null.
/// </summary>
public sealed record AgentRunStep(int Index, string Kind, string? Role, string? Text, string? Name, string? Arguments, string? Result,
    Guid? ChangeSetId, DateTimeOffset? AtUtc, bool FullResultStored = false)
{
    public const string Message = "message", Notice = "notice", Call = "call", ResultKind = "result", Refused = "refused", Proposed = "proposed", Instructions = "instructions";

    /// <summary>The step in one line, for a list of runs.</summary>
    public string Line() => Kind switch
    {
        Message or Notice => Text ?? "",
        Call => $"{Name}({Arguments})",
        Refused => $"{Name}: {Text}",
        Proposed => $"Proposed {ChangeSetId}",
        Instructions => Text ?? "Instructions",
        _ => $"{Name} answered",
    } is var line && line.Length > 120 ? line[..119] + "…" : line;
}

/// <summary>The steps of a conversation, from its messages: what the agent was told, called, got back and proposed.</summary>
internal static class AgentRunSteps
{
    public static IReadOnlyList<AgentRunStep> Of(AgentConversation c)
    {
        var steps = new List<AgentRunStep>();
        var tools = new Dictionary<string, string>(StringComparer.Ordinal); // call id → tool name
        void Add(string kind, string? role = null, string? text = null, string? name = null, string? args = null, string? result = null, Guid? cs = null, DateTimeOffset? at = null, bool full = false) =>
            steps.Add(new AgentRunStep(steps.Count, kind, role, text, name, args, result, cs, at, full));

        foreach (var m in c.Messages)
            foreach (var content in m.Contents)
                switch (content)
                {
                    case TextContent t when m.Role == ChatRole.User && !string.IsNullOrEmpty(t.Text):
                        // A turn the chat added for the agent is a notice by its mark (ChatNotices), never by its text.
                        if (ChatNotices.Of(m) is not null) Add(AgentRunStep.Notice, text: t.Text, at: m.CreatedAt);
                        else Add(AgentRunStep.Message, "user", t.Text, at: m.CreatedAt);
                        // What the run's contributors gave (ADR 0026 point 3): the refs, never the text. Marked by the server on the message.
                        if (m.AdditionalProperties?.TryGetValue(AgentInstructions.MessageKey, out var used) == true && Raw(used) is { Length: > 0 } json)
                            Add(AgentRunStep.Instructions, text: InstructionLine(json), result: json, at: m.CreatedAt);
                        break;
                    case TextContent t when m.Role == ChatRole.Assistant && !string.IsNullOrEmpty(t.Text):
                        Add(AgentRunStep.Message, "assistant", t.Text, at: m.CreatedAt);
                        break;
                    case FunctionCallContent call:
                        tools[call.CallId] = call.Name;
                        Add(AgentRunStep.Call, name: call.Name, args: JsonSerializer.Serialize(call.Arguments ?? new Dictionary<string, object?>()), at: m.CreatedAt);
                        break;
                    case FunctionResultContent r:
                        var name = tools.GetValueOrDefault(r.CallId);
                        var raw = Raw(r.Result);
                        var (error, proposed) = Read(raw);
                        // Result stays what the model got (capped, ADR 0020 §1); the full one is kept beside it and only flagged here.
                        var full = r.AdditionalProperties?.ContainsKey(ToolResultCap.FullResultKey) == true;
                        Add(error is null ? AgentRunStep.ResultKind : AgentRunStep.Refused, text: error, name: name, result: raw, at: m.CreatedAt, full: full);
                        if (proposed is { } id && c.Proposed.Contains(id)) Add(AgentRunStep.Proposed, name: name, cs: id, at: m.CreatedAt);
                        break;
                }
        return steps;
    }

    /// <summary>
    /// The result as the agent got it: a tool's JSON in the form the run handed it on (VetoableAgent: compact JSON - stores may
    /// keep it indented), a plain string as it is.
    /// </summary>
    private static string Raw(object? result) => result switch
    {
        null => "null",
        JsonElement { ValueKind: JsonValueKind.String } s => s.GetString()!,
        JsonElement e => JsonSerializer.Serialize(e),
        string s => s,
        _ => JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
    };

    private static string InstructionLine(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var refs = doc.RootElement.TryGetProperty("used", out var u) ? u.EnumerateArray().Select(r => $"{r.GetProperty("id").GetString()} v{r.GetProperty("version").GetInt32()}").ToList() : [];
            var more = doc.RootElement.TryGetProperty("dropped", out var d) && d.GetArrayLength() > 0 ? $"; {d.GetArrayLength()} left out (too long)" : "";
            more += doc.RootElement.TryGetProperty("unavailable", out var n) && n.GetArrayLength() > 0 ? "; instructions unavailable" : "";
            return (refs.Count > 0 ? "Used: " + string.Join(", ", refs) : "Used no added instructions") + more;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return "Instructions"; }
    }

    private static (string? Error, Guid? Proposed) Read(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return (null, null);
            var error = r.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            var id = r.TryGetProperty("changeSetId", out var c) && c.TryGetGuid(out var g) ? g : (Guid?)null;
            return (error, id);
        }
        catch (JsonException) { return (null, null); }
    }
}
