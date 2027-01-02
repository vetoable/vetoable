using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>How rows, keys and values are read and written as diff text: the provider value in one closed set of types (ADR 0003).</summary>
internal sealed partial class DiffCapture
{
    private static IEnumerable<(string Name, PropertyEntry Entry, IProperty Prop)> Properties(EntityEntry e)
    {
        foreach (var p in e.Properties) yield return (p.Metadata.Name, p, p.Metadata);
        foreach (var c in e.ComplexProperties)
        foreach (var p in c.Properties)
            yield return ($"{c.Metadata.Name}.{p.Metadata.Name}", p, p.Metadata);
    }

    /// <summary>The row's key as shown: a key part that is a foreign key to a new row is that row's "+n" (final review S3, C5).</summary>
    private string RowKey(EntityEntry e, bool current) =>
        RecordKey.Join(e.Metadata.FindPrimaryKey()!.Properties.Select(p =>
            Value(p, current ? e.Property(p.Name).CurrentValue : e.Property(p.Name).OriginalValue).Text).ToList());

    private static object?[] KeyValues(EntityEntry e, bool current) =>
        e.Metadata.FindPrimaryKey()!.Properties.Select(p => current ? e.Property(p.Name).CurrentValue : e.Property(p.Name).OriginalValue).ToArray();

    private static string KeyOf(EntityEntry e, bool current) =>
        RecordKey.Join(e.Metadata.FindPrimaryKey()!.Properties.Select(p =>
            Format(Provider(p, current ? e.Property(p.Name).CurrentValue : e.Property(p.Name).OriginalValue))).ToList());

    /// <summary>The provider value (after the ValueConverter), formatted; a foreign key to a new row is a typed reference.</summary>
    private (string? Text, string? Ref) Value(IProperty prop, object? v)
    {
        var text = Text(prop, v);
        if (text is null || !prop.IsForeignKey()) return (text, null);
        foreach (var fk in prop.GetContainingForeignKeys())
        {
            var root = fk.PrincipalEntityType.GetRootType().ClrType;
            if (_generated.TryGetValue((root, text), out var target)) return (target.Key, root.Name);
        }
        return (text, null);
    }

    internal static object? Provider(IProperty prop, object? v) =>
        v is not null && prop.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(v) : v;

    /// <summary>The closed set of value types (ADR 0003), one text each: <see cref="DiffValueText"/>, shared with every adapter (ADR 0034).</summary>
    internal static string? Format(object? v) => DiffValueText.Format(v);

    /// <summary>
    /// A value Vetoable cannot show (ADR 0019 §1): its provider type is outside the closed set (pgvector's Vector, tsvector,
    /// inet, a spatial type). Not in the semantic model; people see <see cref="NotShown"/>. Keys and foreign keys never are.
    /// </summary>
    internal static bool IsOpaque(IProperty p) => !p.IsKey() && !p.IsForeignKey() && !IsSupported(ProviderType(p));

    internal static Type ProviderType(IProperty p) => p.GetTypeMapping().Converter?.ProviderClrType ?? p.ClrType;

    /// <summary>"Vector", "List&lt;Point&gt;" read as "List".</summary>
    internal static string TypeName(IProperty p) => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType).Name.Split('`')[0];

    internal static string NotShown(IProperty p) => $"(not shown: type {TypeName(p)})";
    internal static string ChangedNotShown(IProperty p) => $"(changed, not shown: type {TypeName(p)})";

    /// <summary>A value as changes show it: the formatted provider value, or <see cref="NotShown"/> for an opaque one.</summary>
    internal static string? Text(IProperty p, object? v) => v is null ? null : IsOpaque(p) ? NotShown(p) : Format(Provider(p, v));

    /// <summary>Supported provider types: scalars of the closed set, and collections of them.</summary>
    internal static bool IsSupported(Type t) => DiffValueText.IsSupported(t);
}
