namespace Vetoable.AspNetCore;

/// <summary>
/// The one rule for a field's value in anything a person reads (ADR 0016 §15): the person may read the entity and, if the
/// field is sensitive - itself, a key with a sensitive key field, or a foreign key to such a key - holds
/// <see cref="IVetoableAuthorizer.CanReadSensitiveAsync"/> for it. The card's changes, keys, titles, history and the
/// effects' field references all ask it.
/// </summary>
public sealed class PersonFieldPolicy(IVetoableAuthorizer auth, Principal me, SemanticModel? model)
{
    private readonly Dictionary<string, bool> _entities = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), bool> _sensitive = new();

    /// <summary>Is the field sensitive for people: the field, a sensitive key, or a reference to one?</summary>
    public bool IsSensitive(string entity, string field)
    {
        if (model?.Entity(entity) is not { } e || e.Fields.FirstOrDefault(f => f.Name == field) is not { } f) return false;
        return f.Sensitive || f.IsKey && KeySensitive(entity)
            || e.Relationships.Any(r => r.Kind == RelationshipKind.One && r.ForeignKey.Contains(field) && KeySensitive(r.Target));
    }

    private bool KeySensitive(string entity) => model?.Entity(entity)?.Fields.Any(f => f.IsKey && f.Sensitive) == true;

    /// <summary>May the person read this entity at all?</summary>
    public async Task<bool> MayReadEntityAsync(string entity, CancellationToken ct)
    {
        if (!_entities.TryGetValue(entity, out var read)) _entities[entity] = read = await auth.CanReadAsync(me, entity, ct);
        return read;
    }

    public async Task<bool> MayReadAsync(string entity, string field, CancellationToken ct)
    {
        if (!_entities.TryGetValue(entity, out var read)) _entities[entity] = read = await auth.CanReadAsync(me, entity, ct);
        if (!read) return false;
        if (!IsSensitive(entity, field)) return true;
        if (!_sensitive.TryGetValue((entity, field), out var may)) _sensitive[(entity, field)] = may = await auth.CanReadSensitiveAsync(me, entity, field, ct);
        return may;
    }

    /// <summary>May the person read this entity's key: every key field.</summary>
    public async Task<bool> MayReadKeyAsync(string entity, CancellationToken ct)
    {
        foreach (var k in model?.Entity(entity)?.Fields.Where(f => f.IsKey) ?? [])
            if (!await MayReadAsync(entity, k.Name, ct)) return false;
        return true;
    }

    /// <summary>A changed row as this person may read it: *** (type masked) for every value of a field they may not read, and for the key.</summary>
    public async Task<PersonEntityChange> ShowAsync(PersonEntityChange c, CancellationToken ct)
    {
        var fields = new List<PersonFieldChange>();
        foreach (var f in c.Fields)
            fields.Add(await MayReadAsync(c.Entity, f.Field, ct) ? f : f with
            {
                Before = Hide(f.Before), After = Hide(f.After), Now = Hide(f.Now), Type = "masked", Currency = null,
            });
        var key = c.NotARecordYet || await MayReadKeyAsync(c.Entity, ct) ? c.Key : EffectText.Masked; // a placeholder ("+1") names no data; a real key that starts with "+" does
        var mayName = await MayReadNameAsync(c.Entity, ct); // ADR 0019 §7
        return c with
        {
            Key = key, Fields = fields,
            DisplayName = mayName ? c.DisplayName : Hide(c.DisplayName), DisplayNameNow = mayName ? c.DisplayNameNow : Hide(c.DisplayNameNow),
        };
    }

    /// <summary>May the person read this entity's display field (its records' names, ADR 0019 §7)?</summary>
    public async Task<bool> MayReadNameAsync(string entity, CancellationToken ct) =>
        model?.Entity(entity)?.DisplayField is not { } field || await MayReadAsync(entity, field, ct);

    private static string? Hide(string? value) => value is null ? null : EffectText.Masked;
}
