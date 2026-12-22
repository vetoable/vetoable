using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// The field that names a record for people (ADR 0019 §7): vetoable.json's <c>displayField</c>, else the first string property
/// named DisplayName, Name or Title; none: people read the label and key ("Catalog item 99").
/// </summary>
internal sealed class DisplayFields(VetoableJson? json)
{
    private static readonly string[] Conventional = ["DisplayName", "Name", "Title"];

    public IProperty? Of(IEntityType t) => Resolve(t, json);

    /// <summary>A displayField that is not a string field of the entity stops startup (<see cref="SemanticModelBuilder"/>).</summary>
    internal static IProperty? Resolve(IEntityType t, VetoableJson? json)
    {
        if (json?.Entity(t.ClrType.Name)?.DisplayField is { } said)
            return t.FindProperty(said) is { } p && !p.IsShadowProperty() && p.ClrType == typeof(string) ? p
                : throw new InvalidOperationException($"vetoable.json: displayField '{said}' of {t.ClrType.Name} is not a string field of the entity.");
        return Conventional.Select(t.FindProperty).FirstOrDefault(p => p is not null && !p.IsShadowProperty() && p.ClrType == typeof(string));
    }
}

internal sealed partial class DiffCapture
{
    /// <summary>The display field of an entity type (ADR 0019 §7), set by the runner; null: no names.</summary>
    public Func<IEntityType, IProperty?>? DisplayOf { get; set; }

    /// <summary>
    /// The row's name as people knew it: before the change for a changed or deleted row (the database's value when it was read),
    /// after it for a new row (its latest save). Kept with the diff, never fingerprinted.
    /// </summary>
    private void NameRow(Item item, EntityEntry entry, PropertyValues? database)
    {
        if (NestedFields.IsNested(entry.Metadata) || DisplayOf?.Invoke(entry.Metadata) is not { } p || item.Display is not null && item.Kind != ChangeKind.Added) return;
        var value = item.Kind == ChangeKind.Added ? entry.Property(p.Name).CurrentValue
            : database is not null && TryDatabaseValue(database, p, out var stored) ? stored : entry.Property(p.Name).OriginalValue;
        item.Display = Text(p, value) is { Length: > 0 } text ? text : null;
    }
}
