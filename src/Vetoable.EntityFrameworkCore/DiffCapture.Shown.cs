using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>The diff as it is shown and fingerprinted, and as it is kept: owned rows under their owner (ADR 0027), stamped fields (ADR 0028).</summary>
internal sealed partial class DiffCapture
{
    public Diff ToDiff(IEnumerable<(string Kind, string Description, string PayloadJson)> effects, IReadOnlyList<string> replay) =>
        Declare(new(Changes(masked: true), effects.Select(e => new PlannedEffect(e.Kind, e.Description, e.PayloadJson)).ToList()) { Replay = replay.ToList() });

    /// <summary>The stamped declarations of the entities the diff changes, in the diff (ADR 0028 §8): nothing for an entity that declares none.</summary>
    private Diff Declare(Diff diff) => Stamped.Any
        ? diff with { Declared = diff.Changes.Select(c => c.Entity).Distinct(StringComparer.Ordinal).SelectMany(Stamped.Declarations).Order(StringComparer.Ordinal).ToList() }
        : diff;

    /// <summary>The same diff with the real values of the rows it inserts (ADR 0021): what the apply wrote, for the audit and take-back.</summary>
    public Diff Unmasked(Diff diff) => diff with { Changes = Changes(masked: false) };

    private List<EntityChange> Changes(bool masked)
    {
        var list = new List<EntityChange>();
        foreach (var i in Rows.Where(i => !i.Removed && !NestedFields.IsNested(i.Type)))
        {
            var after = masked && i.Kind == ChangeKind.Added && Volatile is { } v
                ? v.Mask(i.Name, i.Fields.ToDictionary(f => f.Key, f => f.Value.After, StringComparer.Ordinal))
                : null;
            var change = new EntityChange(i.Name, i.Key, i.Kind,
                i.Fields.Where(f => f.Value.Before != f.Value.After)
                    .Select(f => Stamp(masked, i.Name, f.Key, f.Value.Before, after is null ? f.Value.After : after[f.Key], f.Value.Ref)).ToList()) { DisplayName = i.Display, PlaceholderKey = i.Placeholder };
            if (change.Kind != ChangeKind.Modified || change.Fields.Count > 0) list.Add(change);
        }
        // An owned row is part of its owner's row: its fields join the owner's change as "ShipToAddress.Street" (ADR 0027 §2).
        foreach (var i in Rows.Where(i => !i.Removed && NestedFields.IsNested(i.Type)))
        {
            var root = NestedFields.Root(i.Type).ClrType.Name;
            var prefix = NestedFields.PathOf(i.Type) + ".";
            var ownerKey = i.Type.FindOwnership()!.Properties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal); // the owner's key, shown once on the owner
            var fields = i.Fields.Where(f => f.Value.Before != f.Value.After && !ownerKey.Contains(f.Key))
                .Select(f => Stamp(masked, root, prefix + f.Key, f.Value.Before, f.Value.After, f.Value.Ref)).ToList();
            if (fields.Count == 0) continue;
            var at = list.FindIndex(c => c.Entity == root && c.Key == i.Key);
            if (at >= 0) list[at] = list[at] with { Fields = list[at].Fields.Concat(fields).ToList() };
            else list.Add(new EntityChange(root, i.Key, ChangeKind.Modified, fields) { PlaceholderKey = false });
        }
        return masked && Stamped.Any ? list.Select(StampedRow).ToList() : list;
    }

    /// <summary>
    /// Whether a stamped value changed depends on the run when it names a person: the same user saving twice writes the same name,
    /// the approver does not. So a changed row shows every stamped person field of its entity, whatever it wrote (a time or a token is
    /// new on every run); a row whose only changes are stamped fields stays in the diff, never dropped: the proposal and the apply then agree
    /// on which rows and fields are in it (ADR 0028 §2, §3).
    /// </summary>
    private EntityChange StampedRow(EntityChange change)
    {
        if (Stamped.Of(change.Entity) is not { } stamped || change.Kind != ChangeKind.Modified) return change;
        // Every row the run writes is in the proposal (ADR 0028 §3): a row whose only changes are stamped fields stays, with "(set when applied)"
        // on both sides; a stamp from empty to set (or back) differs in the proposal and its fingerprint. The card folds the rest.
        var missing = stamped.Where(s => s.Value == StampKind.Person && change.Fields.All(f => f.Field != s.Key)).Select(s => s.Key)
            .Select(path => new FieldChange(path, StampedColumns.Placeholder, StampedColumns.Placeholder));
        return change with { Fields = change.Fields.Concat(missing).ToList() };
    }

    /// <summary>One field of the diff: a stamped one reads "(set when applied)" in the proposal and its fingerprint, the real value in the applied diff.</summary>
    private FieldChange Stamp(bool masked, string entity, string path, string? before, string? after, string? reference) =>
        masked ? new FieldChange(path, Stamped.Shown(entity, path, before), Stamped.Shown(entity, path, after)) { Ref = reference }
               : new FieldChange(path, before, after) { Ref = reference };

    /// <summary>
    /// What a stamped field was set to must be a time, a person or a token as declared (ADR 0028 §3). Run at the end of every dry run
    /// and apply, before anything is stored; the first wrong value is returned as a sentence for people.
    /// </summary>
    public string? VerifyStamps(StampedColumns.Context run)
    {
        if (!Stamped.Any) return null;
        foreach (var i in Rows.Where(i => !i.Removed && i.Kind != ChangeKind.Deleted))
        {
            var nested = NestedFields.IsNested(i.Type);
            var entity = nested ? NestedFields.Root(i.Type).ClrType.Name : i.Name;
            var prefix = nested ? NestedFields.PathOf(i.Type) + "." : "";
            if (Stamped.Of(entity) is not { } stamped) continue;
            foreach (var (name, f) in i.Fields)
                if (stamped.TryGetValue(prefix + name, out var kind) && f.Ref is null && f.After != "(set by the database)"
                    && Stamped.Verify(entity, i.Key, prefix + name, kind, f.Before, f.After, run) is { } wrong)
                    return wrong;
        }
        return null;
    }
}
