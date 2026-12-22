using System.Text.Json;
using static Vetoable.CanonicalText;

namespace Vetoable;

/// <summary>
/// The payloads of the audit entries Vetoable writes, version 2 (ADR 0029 §5): camelCase keys in a fixed order, through the
/// canonical writer, so the text that is hashed is decided here and nowhere else. Never a value of the diff (AU-6): names, counts, hashes.
/// </summary>
internal static class AuditPayload
{
    public const string Empty = "{}";

    public static string Proposed(ChangeSet cs)
    {
        var members = new List<(string, string)>
        {
            ("actionName", String(cs.Action.ActionName)),
            ("signatureHash", String(cs.Action.SignatureHash)),
            ("argumentsHash", String(ArgumentsHash(cs.Action.ArgumentsJson))),
            ("fingerprint", String(cs.Fingerprint)),
            ("record", String(DiffFingerprint.RecordOf(cs.Diff))),
            ("requiredApprovals", Number(cs.RequiredApprovals)),
            ("expiresAtUtc", String(Time(cs.ExpiresAtUtc))),
            ("modelHash", String(cs.ModelHash)),
            ("revertOf", String(cs.RevertOf?.ToString("D"))),
            ("initiator", String(cs.Initiator.ToString())),
        };
        if (!cs.Origin.IsNone) members.Add(("origin", Origin(cs.Origin))); // only when there is one (ADR 0026 point 4)
        return Object(members.ToArray());
    }

    public static string Origin(ChangeSetOrigin o) => Object(
        ("isTrial", Bool(o.IsTrial)),
        ("instructions", Array(o.Instructions.Select(i => Object(("source", String(i.Source)), ("id", String(i.Id)), ("version", Number(i.Version)))))),
        ("runId", String(o.RunId)),
        ("trigger", String(o.Trigger)),
        ("causedBy", String(o.CausedBy?.ToString("D"))));

    /// <summary>An approval or a rejection: the reason typed, the fingerprint decided on, and the development mark (ADR 0029 §6, §7).</summary>
    public static string Decision(Approval a) =>
        Object(("reason", String(a.Reason)), ("fingerprint", String(a.Fingerprint)), ("selfApprovalInDevelopment", Bool(a.SelfApprovalInDevelopment)));

    public static string Applied(string fingerprint, Diff applied) =>
        Object(("fingerprint", String(fingerprint)), ("appliedRecord", String(DiffFingerprint.RecordOf(applied))));

    public static string Reason(string? reason) => Object(("reason", String(reason)));

    /// <summary>A Failed entry of an apply refused because the stored suggestion is not what its log describes: the parts that differ.</summary>
    public static string Mismatch(string reason, IEnumerable<string> elements) => Object(("reason", String(reason)), ("elements", Array(elements.Select(String))));

    public static string Retry(int attempts, string reason) => Object(("attempts", Number(attempts)), ("reason", String(reason)));

    /// <summary>The other suggestion of a take-back event.</summary>
    public static string By(Guid changeSetId) => Object(("by", String(changeSetId.ToString("D"))));

    public static string Question(Guid questionId) => Object(("questionId", String(questionId.ToString("D"))));

    /// <summary>The arguments of an action as the log names them: their hash, never their text.</summary>
    public static string ArgumentsHash(string argumentsJson) => Sha256(argumentsJson);

    /// <summary>
    /// A member of a payload as text, by its version 2 name or its version 1 name (the same word, capitalised): entries written
    /// before ADR 0029 still read. Null when it is not there, is null, or the payload is not a JSON object.
    /// </summary>
    public static string? Text(string payloadJson, string name) => Find(payloadJson, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static long? Whole(string payloadJson, string name) => Find(payloadJson, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt64(out var n) ? n : null;

    public static bool? Flag(string payloadJson, string name) => Find(payloadJson, name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } v ? v.GetBoolean() : null;

    public static bool Has(string payloadJson, string name) => Find(payloadJson, name) is not null;

    /// <summary>The origin a Proposed entry states; <see cref="ChangeSetOrigin.None"/> when it states none; null when it cannot be read.</summary>
    public static ChangeSetOrigin? OriginOf(string payloadJson)
    {
        if (Find(payloadJson, "origin") is not { } o) return ChangeSetOrigin.None;
        try { return o.Deserialize<ChangeSetOrigin>(AnyCase); }
        catch (JsonException) { return null; }
    }

    private static readonly JsonSerializerOptions AnyCase = new() { PropertyNameCaseInsensitive = true };

    private static JsonElement? Find(string payloadJson, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var key in new[] { name, char.ToUpperInvariant(name[0]) + name[1..] })
                if (doc.RootElement.TryGetProperty(key, out var v)) return v.Clone();
            return null;
        }
        catch (JsonException) { return null; }
    }
}
