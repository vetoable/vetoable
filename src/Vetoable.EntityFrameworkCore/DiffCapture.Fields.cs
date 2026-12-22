using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>References in effects (ADR 0004 §7, ADR 0016 §12): rows and fields an effect names, shown with placeholders, given real keys at apply.</summary>
internal sealed partial class DiffCapture
{
    /// <summary>A row an effect refers to (ADR 0004 §7): bound to the row when the object is saved, or at once for an existing row.</summary>
    private sealed class RefTarget { public object? Pending; public Item? Row; public string? Existing; public string? Entity; public string? Field; }
    private readonly List<RefTarget> _refs = new();
    // A marker an action's data cannot guess: a per-run nonce (an agent's text that looks like a marker stays text).
    private readonly string RefMarker = $"@@vetoable.ref.{Guid.NewGuid():N}.";

    /// <summary>
    /// IVetoableOutbox.Ref inside a run: a marker that <see cref="ResolveRefs"/> turns into the row's key as shown - its
    /// placeholder for a new row with a generated key - and <see cref="WithRealKeys"/> into its real key.
    /// </summary>
    public string Ref(object row) => Track(row, null);

    private string Track(object row, string? field)
    {
        var entry = _ctx!.Entry(row);
        var target = new RefTarget { Entity = Name(entry), Field = field };
        if (entry.State is EntityState.Unchanged or EntityState.Modified or EntityState.Deleted)
        {
            var key = KeyOf(entry, current: false);
            if (_rows.TryGetValue((Name(entry), key), out var item)) target.Row = item; // a row of this change (a saved new row included)
            else target.Existing = RowKey(entry, current: false);
        }
        else target.Pending = row; // new or not tracked yet: bound when it is saved
        lock (_refs) { _refs.Add(target); return $"{RefMarker}{_refs.Count - 1}@@"; }
    }

    private static string RefToken(Item item) => $"{{{{ref {item.Name} {item.Key}}}}}";

    /// <summary>The effects as shown: every marker is the row's key, a new row's placeholder as "{{ref Entity +n}}".</summary>
    public IEnumerable<(string Kind, string Description, string PayloadJson)> ResolveRefs(IEnumerable<(string Kind, string Description, string PayloadJson)> effects)
    {
        string Shown(int i)
        {
            var t = i < _refs.Count ? _refs[i] : throw new VetoableException("An effect refers to a row through an unknown reference.");
            if (t.Existing is null && (t.Row is null || t.Row.Removed))
                throw new VetoableException("An effect refers to a row the change does not save. Save the row in the action, or do not refer to it.");
            if (t.Field is not null) return EffectText.FieldToken(t.Row?.Name ?? t.Entity!, t.Existing ?? t.Row!.Key, t.Field);
            var shown = t.Existing ?? (t.Row!.Placeholder ? RefToken(t.Row) : t.Row.Key);
            return shown.Contains(EffectText.FieldPrefix, StringComparison.Ordinal)
                ? throw new VetoableException("An effect refers to a row whose key reads like a field reference; Vetoable cannot show it safely.")
                : shown;
        }
        // Only a literal that apply would rewrite is refused: the placeholder of a new row of THIS change (retro R2, recheck B3).
        var tokens = Rows.Where(i => i.Placeholder && !i.Removed).Select(RefToken).ToList();
        string Replace(string text, bool json) => text.Contains(EffectText.FieldPrefix, StringComparison.Ordinal)
            ? throw new VetoableException($"An effect's text contains \"{EffectText.FieldPrefix.Trim()}\", which Vetoable uses for a field it reads at delivery. Use IVetoableOutbox.Field.")
            : tokens.FirstOrDefault(t => text.Contains(t, StringComparison.Ordinal)) is { } typed
            ? throw new VetoableException($"An effect's text contains \"{typed}\", which Vetoable uses for a new row of this change. Use IVetoableOutbox.Ref.")
            : System.Text.RegularExpressions.Regex.Replace(text, System.Text.RegularExpressions.Regex.Escape(RefMarker) + @"(\d+)@@", m =>
        {
            var shown = Shown(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            return json ? JsonEncodedText.Encode(shown, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() : shown;
        });
        return effects.Select(e => (e.Kind, Replace(e.Description, json: false), Replace(e.PayloadJson, json: true))).ToList();
    }
    /// <summary>
    /// IVetoableOutbox.Field inside a run (ADR 0016 §12): a marker that <see cref="ResolveRefs"/> turns into
    /// "{{field Customer 2 Email}}" - the row as Ref shows it, and the field - never the value.
    /// </summary>
    public string Field(object row, string field)
    {
        ArgumentNullException.ThrowIfNull(row);
        var entry = _ctx!.Entry(row);
        if (entry.Metadata.FindProperty(field) is null)
            throw new VetoableException($"{Name(entry)} has no field {field}: IVetoableOutbox.Field names a field of the row.");
        return Track(row, field);
    }

    /// <summary>"+n" → the real key, only where it is a placeholder: keys of new rows and typed references (N9).</summary>
    public Diff WithRealKeys(Diff diff)
    {
        var placeholders = Rows.Where(i => i.Placeholder && !i.Removed).ToList();
        string? RealKey(string entity, string key) =>
            placeholders.FirstOrDefault(i => i.Name == entity && i.Key == key)?.RealKey;
        string? RealRef(string root, string key) =>
            placeholders.FirstOrDefault(i => i.Key == key && i.Type.GetRootType().ClrType.Name == root)?.RealKey;

        string? NewRowKey(string entity, string key) =>
            Rows.FirstOrDefault(i => !i.Removed && i.Kind == ChangeKind.Added && i.Name == entity && i.Key == key)?.RealKey;

        return diff with
        {
            Changes = diff.Changes.Select(c => c with
            {
                Key = RealKey(c.Entity, c.Key) ?? NewRowKey(c.Entity, c.Key) ?? c.Key,
                PlaceholderKey = false, // applied: every row has its real key
                Fields = c.Fields.Select(f => f is { Ref: not null, After: not null } && RealRef(f.Ref, f.After) is { } r ? f with { After = r } : f).ToList(),
            }).ToList(),
            Effects = diff.Effects.Select(e => e with
            {
                Description = RealTokens(e.Description, placeholders, json: false),
                PayloadJson = RealTokens(e.PayloadJson, placeholders, json: true),
            }).ToList(),
        };
    }

    /// <summary>"{{ref Entity +n}}" in an effect → the row's real key (ADR 0004 §7).</summary>
    private static string RealTokens(string text, List<Item> placeholders, bool json)
    {
        foreach (var item in placeholders)
        {
            if (item.RealKey is null) continue;
            var real = json ? JsonEncodedText.Encode(item.RealKey, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() : item.RealKey;
            text = text.Replace(RefToken(item), real, StringComparison.Ordinal);
            // a field of a new row: the same reference with the real key, read at delivery (ADR 0016 §12)
            text = text.Replace($"{EffectText.FieldPrefix}{item.Name} {item.Key} ", $"{EffectText.FieldPrefix}{item.Name} {real} ", StringComparison.Ordinal);
        }
        return text;
    }
}
