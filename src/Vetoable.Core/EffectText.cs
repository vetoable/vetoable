using System.Text.RegularExpressions;

namespace Vetoable;

/// <summary>A field an effect names (ADR 0016 §12): "{{field Customer 2 Email}}"; the key of a row the change creates is "+n".</summary>
public sealed record EffectField(string Entity, string Key, string Field);

/// <summary>How a planned effect reads to people before it is applied.</summary>
public static partial class EffectText
{
    public const string Masked = "***";
    public const string FieldPrefix = "{{field ";

    /// <summary>The reference IVetoableOutbox.Field leaves in an effect.</summary>
    public static string FieldToken(string entity, string key, string field) => $"{FieldPrefix}{entity} {key} {field}}}}}";

    /// <summary>The fields the text names, each once.</summary>
    public static IReadOnlyList<EffectField> Fields(string text) =>
        FieldTokenRegex().Matches(text).Select(Of).Distinct().ToList();

    /// <summary>Every field reference replaced by <paramref name="value"/>'s answer.</summary>
    public static string ReplaceFields(string text, Func<EffectField, string> value) =>
        FieldTokenRegex().Replace(text, m => value(Of(m)));

    /// <summary>
    /// An effect may name a row the change creates: until it is applied, its key is a placeholder "{{ref Refund +1}}" (the
    /// fingerprint keeps it so; on apply it becomes the real key alone, "17", ADR 0004 §7). People read the row it names:
    /// "the new refund", in its words ("the new order line"; the second new one of the same entity: "the new refund 2", ADR
    /// 0016 §18); a real key stays as it is. A field
    /// reference reads *** here: only a reader who may read the field gets its value (ADR 0016 §12).
    /// </summary>
    /// <param name="diff">The diff the effect belongs to: it says which keys are placeholders (<see cref="RecordRef.IsNotARecordYet(Diff, string, string)"/>).
    /// Without it (a text with no diff at hand) a key is read by its "+", as before the mark existed.</param>
    public static string ForPeople(string description, Diff? diff = null) =>
        RefToken().Replace(ReplaceFields(description, _ => Masked), m =>
        {
            var key = m.Groups["key"].Value;
            var placeholder = diff is null || diff.Changes.All(c => c.PlaceholderKey is null) // no diff, or one stored before the mark
                ? key.StartsWith('+')
                : diff.Changes.Any(c => c.Entity == m.Groups["entity"].Value) // the token names the root entity; a diff that names the row by another (a derived type) is matched by key
                    ? RecordRef.IsNotARecordYet(diff, m.Groups["entity"].Value, key)
                    : diff.Changes.Any(c => c.Key == key && RecordRef.IsNotARecordYet(c));
            if (!placeholder) return key;
            var entity = Words(m.Groups["entity"].Value);
            return key == "+1" ? $"the new {entity}" : $"the new {entity} {key[1..]}";
        });

    /// <summary>"OrderLine" → "order line".</summary>
    private static string Words(string entity) => CamelWords().Replace(entity, " $1").Trim().ToLowerInvariant();

    [GeneratedRegex("(?<!^)([A-Z])")]
    private static partial Regex CamelWords();

    private static EffectField Of(Match m) => new(m.Groups["entity"].Value, m.Groups["key"].Value, m.Groups["field"].Value);

    [GeneratedRegex(@"\{\{ref (?<entity>\S+) (?<key>[^}]+)\}\}")]
    private static partial Regex RefToken();

    [GeneratedRegex(@"\{\{field (?<entity>\S+) (?<key>[^}]+) (?<field>[^\s}]+)\}\}")]
    private static partial Regex FieldTokenRegex();
}
