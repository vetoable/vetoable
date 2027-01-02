namespace Vetoable;

/// <summary>One record of the app: the entity as diffs name it and the key as diffs show it ("Order", "10249").</summary>
public sealed record RecordRef(string Entity, string Key)
{
    /// <summary>Longer keys are not indexed (ADR 0016, written limits).</summary>
    public const int MaxKeyLength = 512, MaxEntityLength = 128;

    /// <summary>
    /// The records a ChangeSet touches: rows of its diff that exist (a new row's "+n" is not a record yet) and every row of the
    /// diff of its apply, with real keys. What the store indexes with every write of the ChangeSet.
    /// </summary>
    public static IReadOnlyList<RecordRef> Of(ChangeSet cs) =>
        cs.Diff.Changes.Where(c => !IsNotARecordYet(c)).Concat(cs.AppliedDiff?.Changes ?? [])
            .Select(c => new RecordRef(c.Entity, c.Key))
            .Where(r => r.Key.Length <= MaxKeyLength && r.Entity.Length <= MaxEntityLength)
            .Distinct().ToList();

    /// <summary>
    /// A row the change creates, under the "+n" the diff gives it until the database makes its key: what the diff's builder marked
    /// (<see cref="EntityChange.PlaceholderKey"/>). Only for a diff stored before the mark existed is it read off the key, and then only a
    /// created row can be one: a changed or deleted row is named by its real key, whatever that starts with (a phone number "+1 555…").
    /// </summary>
    public static bool IsNotARecordYet(EntityChange change) => change.PlaceholderKey ?? (change.Kind == ChangeKind.Added && change.Key.StartsWith('+'));

    /// <summary>
    /// The same question for a row named by entity and key (an effect's reference, a difference found at apply): the row of the diff
    /// with that name answers. A name the diff has no row for is an existing record, whatever its key starts with.
    /// </summary>
    public static bool IsNotARecordYet(Diff diff, string entity, string key) =>
        diff.Changes.FirstOrDefault(c => c.Entity == entity && c.Key == key) is { } change && IsNotARecordYet(change);

    /// <summary>The rows of a ChangeSet that <see cref="Of"/> leaves out because their entity or key is too long to index.</summary>
    public static IEnumerable<EntityChange> TooLong(ChangeSet cs) =>
        cs.Diff.Changes.Concat(cs.AppliedDiff?.Changes ?? []).Where(c => c.Key.Length > MaxKeyLength || c.Entity.Length > MaxEntityLength);

    /// <summary>"Order:10249" (the first colon splits: entity names have none); null when it is not that shape.</summary>
    public static RecordRef? Parse(string text)
    {
        var colon = text.IndexOf(':');
        return colon > 0 && colon < text.Length - 1 ? new RecordRef(text[..colon], text[(colon + 1)..]) : null;
    }

    public override string ToString() => $"{Entity}:{Key}";
}
