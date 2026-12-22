using System.Globalization;
using Microsoft.Extensions.AI;

namespace Vetoable.Agent;

/// <summary>
/// A typed part of a chat message (design §19). text: Text; change-ref: ChangeSetId; step: Name, Summary; notice: Text;
/// request-status: RequestId, Status. Fields a kind does not use are null.
/// </summary>
public sealed record ChatPart(string Kind, string? Text = null, Guid? ChangeSetId = null, string? Name = null, string? Summary = null,
    string? RequestId = null, string? Status = null)
{
    public const string TextKind = "text", ChangeRef = "change-ref", Step = "step", Refused = "refused", Notice = "notice", RequestStatus = "request-status";
}

public sealed record ChatMessageView(string Id, string Role, DateTimeOffset? AtUtc, IReadOnlyList<ChatPart> Parts, string? ClientMessageId);

/// <summary>
/// The conversation as its audience may read it, built on the server (design §19): staff see the agent's steps and the
/// changes it proposed; a customer never receives a step or a change reference - not hidden in a window, never sent.
/// </summary>
internal static class ChatProjection
{
    public static IReadOnlyList<ChatMessageView> For(AgentConversation c, string audience)
    {
        var staff = audience == ChatAudiences.Staff;
        var byIndex = c.ClientMessages.ToDictionary(kv => kv.Value, kv => kv.Key);
        var result = new List<ChatMessageView>();
        var tools = new Dictionary<string, string>(StringComparer.Ordinal); // call id -> tool, for a refusal
        for (var i = 0; i < c.Messages.Count; i++)
        {
            var m = c.Messages[i];
            var parts = new List<ChatPart>();
            // A turn the chat added for the model (marked, ChatNotices): its text and JSON are the model's; people read one
            // quiet line. A person's message is never one, whatever it starts with.
            if (ChatNotices.Of(m) is { } notice)
            {
                if (staff) result.Add(new ChatMessageView(i.ToString(CultureInfo.InvariantCulture), "assistant", m.CreatedAt, [Notice(notice.ChangeSetId, notice.Status)], null));
                continue;
            }
            foreach (var content in m.Contents)
                switch (content)
                {
                    case TextContent t when string.IsNullOrEmpty(t.Text):
                        break;
                    case TextContent t when m.Role == ChatRole.User || m.Role == ChatRole.Assistant:
                        parts.Add(new ChatPart(ChatPart.TextKind, t.Text));
                        break;
                    case FunctionCallContent call when staff:
                        tools[call.CallId] = call.Name;
                        // The entity it was about, a name (ADR 0013); never what it read.
                        parts.Add(new ChatPart(ChatPart.Step, Name: call.Name, Summary: EntityOf(call)));
                        break;
                    case FunctionResultContent r when staff && Proposed(c, r) is { } id:
                        parts.Add(new ChatPart(ChatPart.ChangeRef, ChangeSetId: id));
                        break;
                    case FunctionResultContent r when staff && Error(r) is { } error:
                        parts.Add(new ChatPart(ChatPart.Refused, Text: error, Name: tools.GetValueOrDefault(r.CallId)));
                        break;
                }
            if (parts.Count == 0) continue;
            var me = m.Role == ChatRole.User && parts.Any(p => p.Kind == ChatPart.TextKind);
            result.Add(new ChatMessageView(i.ToString(CultureInfo.InvariantCulture), me ? "me" : "assistant", m.CreatedAt, parts, byIndex.GetValueOrDefault(i)));
        }
        return result;
    }

    /// <summary>A decided suggestion, as people read it (rehearsal 4): its id and status, and "Your suggestion was applied."</summary>
    internal static ChatPart Notice(Guid changeSetId, ChangeSetStatus status) =>
        new(ChatPart.Notice, Text: $"Your suggestion {ChangeSetStatusWords.Happened(status)}.", ChangeSetId: changeSetId, Status: status.ToString());

    private static string? EntityOf(FunctionCallContent call) =>
        call.Arguments is { } a && a.TryGetValue("entity", out var e) ? e switch
        {
            string s => s,
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } j => j.GetString(),
            _ => null,
        } : null;

    /// <summary>The words a refused tool call answered with (its "error"), as the runs window shows them to the same person.</summary>
    private static string? Error(FunctionResultContent r)
    {
        var raw = r.Result is System.Text.Json.JsonElement e ? e.GetRawText() : r.Result is string str ? str : r.Result is null ? null
            : System.Text.Json.JsonSerializer.Serialize(r.Result, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        if (raw is null) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var x)
                   && x.ValueKind == System.Text.Json.JsonValueKind.String ? x.GetString() : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static Guid? Proposed(AgentConversation c, FunctionResultContent r)
    {
        var raw = r.Result is System.Text.Json.JsonElement e ? e.GetRawText() : r.Result?.ToString();
        if (raw is null) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("changeSetId", out var id)
                   && id.TryGetGuid(out var g) && c.Proposed.Contains(g) ? g : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}
