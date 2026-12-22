using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Vetoable.Agent;

/// <summary>
/// The turns the chat adds for the model (ADR 0008 §3: a suggestion of the conversation was decided), marked outside their
/// text: the message's <c>vetoable.notice</c> property, "{changeSetId} {status}", set only here, on the server. A person's
/// message never has it - whatever its text starts with, it is the person's words, to the people, the operators' run view
/// and the model alike (review of PR #104: prefix matching hid a typed "[Vetoable notification ...").
/// </summary>
internal static class ChatNotices
{
    public const string Key = "vetoable.notice";

    /// <summary>The model's turn for a decided suggestion, marked as a notice.</summary>
    public static ChatMessage Message(string text, Guid changeSetId, ChangeSetStatus status) =>
        new(ChatRole.User, text) { AdditionalProperties = new AdditionalPropertiesDictionary { [Key] = $"{changeSetId:D} {status}" } };

    /// <summary>The change and status of a notice; null for any other message (a person's, the model's).</summary>
    public static (Guid ChangeSetId, ChangeSetStatus Status)? Of(ChatMessage m)
    {
        if (m.Role != ChatRole.User || m.AdditionalProperties?.TryGetValue(Key, out var v) != true) return null;
        var text = v switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } j => j.GetString(), // as stored and read back
            _ => null,
        };
        var parts = text?.Split(' ');
        return parts is [var id, var status] && Guid.TryParse(id, out var g) && Enum.TryParse<ChangeSetStatus>(status, out var s2) ? (g, s2) : null;
    }
}
