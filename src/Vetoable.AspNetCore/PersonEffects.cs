namespace Vetoable.AspNetCore;

/// <summary>
/// Effects as one person reads them (ADR 0016 §12-15): a field reference ("{{field Customer 2 Email}}") is the field's value
/// (the value the change writes, else the value now) if this person may read that field (<see cref="PersonFieldPolicy"/>)
/// and the row (row scope; a row the change creates: the value it writes), else ***. The value safety net masks the rest
/// of the text first, so a value the person may read is not masked again.
/// </summary>
internal sealed class PersonEffects(PersonFieldPolicy fields, Principal me, Diff diff, SemanticModel? model, ICurrentValues? current, IRowScopeCheck? rows)
{
    private readonly Dictionary<EffectField, string> _values = new();

    public async Task<string> TextAsync(PlannedEffect e, IReadOnlyCollection<string> secret, CancellationToken ct)
    {
        foreach (var f in EffectText.Fields(e.Description))
            if (!_values.ContainsKey(f)) _values[f] = await ValueAsync(f, ct) ?? EffectText.Masked;
        var slots = new List<string>();
        var text = EffectText.ReplaceFields(e.Description, f => { slots.Add(_values[f]); return Slot(slots.Count - 1); });
        text = PersonCard.Mask(EffectText.ForPeople(text, diff), secret);
        for (var i = 0; i < slots.Count; i++) text = text.Replace(Slot(i), slots[i], StringComparison.Ordinal);
        return text;
    }

    /// <summary>A stand-in no app text and no masked value contains (private-use characters).</summary>
    private static string Slot(int i) => $"{(char)(0xE100 + i)}";

    /// <summary>The value this person may read, or null.</summary>
    private async Task<string?> ValueAsync(EffectField f, CancellationToken ct)
    {
        if (current is null || model?.Entity(f.Entity)?.Fields.Any(x => x.Name == f.Field) != true) return null;
        if (!await fields.MayReadAsync(f.Entity, f.Field, ct)) return null; // the one rule (ADR 0016 §15)
        var written = diff.Changes.FirstOrDefault(c => c.Entity == f.Entity && c.Key == f.Key)?.Fields.FirstOrDefault(x => x.Field == f.Field);
        if (RecordRef.IsNotARecordYet(diff, f.Entity, f.Key)) return written?.After ?? ""; // a row the change creates (marked so, not read off a "+"): the value it writes
        var record = new RecordRef(f.Entity, f.Key);
        if (rows is not null && !await rows.CanSeeRowAsync(me, record, ct)) return null;
        if (written is not null) return written.After ?? ""; // what the handler will get after apply
        return await current.ReadAsync(record, ct) is { } now ? now.GetValueOrDefault(f.Field) ?? "" : null;
    }
}
