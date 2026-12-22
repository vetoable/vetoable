using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Fields that live in a part of a row (ADR 0027): an owned type in the owner's table or in a table of its own (one per owner), and a
/// single-level complex type. They are fields of the root entity, addressed by their path: <c>Order.ShipToAddress.Street</c> is the
/// field "ShipToAddress.Street" of Order, in the diff, the semantic model, vetoable.json and the attributes of the owned class.
/// Shapes that cannot be shown this way (a collection of owned rows, an owned JSON column, a complex collection) are
/// <see cref="Unshowable"/>: they stay out of the model and an action that writes one is refused.
/// </summary>
internal static class NestedFields
{
    /// <summary>One field of a root entity: its path ("Id", "ShipToAddress.Street") and the property that holds it.</summary>
    internal readonly record struct Field(string Path, IProperty Property, PropertyInfo? Info);

    /// <summary>Why a change to this type cannot be shown, or null when it can (owned and complex shapes only).</summary>
    internal static string? Unshowable(IEntityType type) =>
        Problems(type).FirstOrDefault()
        ?? (type.FindOwnership() is { } own && Unshowable(own.PrincipalEntityType) is not null ? $"{type.DisplayName()} (owned by a type that cannot be shown)" : null);

    /// <summary>What is wrong with this type's own shape, all of it (for the startup note).</summary>
    internal static IEnumerable<string> Problems(IEntityType type)
    {
        foreach (var c in type.GetDeclaredComplexProperties())
        {
            if (c.IsCollection) yield return $"{type.DisplayName()}.{c.Name} (complex collection)";
            if (c.ComplexType.GetComplexProperties().Any()) yield return $"{type.DisplayName()}.{c.Name} (nested complex type)";
            if (c.ComplexType.IsMappedToJson()) yield return $"{type.DisplayName()}.{c.Name} (JSON column)";
        }
        if (type.FindOwnership() is not { } own) yield break;
        var label = own.PrincipalToDependent is { } nav ? $"{own.PrincipalEntityType.DisplayName()}.{nav.Name}" : type.DisplayName(); // "Passkey.Data"
        if (type.IsMappedToJson()) yield return $"{label} (owned JSON)";
        else if (!own.IsUnique) yield return $"{label} (OwnsMany)";
        else if (own.PrincipalToDependent is null) yield return $"{label} (owned type with no property on its owner)";
        else if (type.FindPrimaryKey() is not { } key || !key.Properties.SequenceEqual(own.Properties))
            yield return $"{label} (owned type with a key of its own)";
    }

    /// <summary>An owned type shown as fields of its owner (one per owner, in its table or the owner's).</summary>
    internal static bool IsNested(IEntityType type) => type.IsOwned() && Unshowable(type) is null;

    /// <summary>The entity that owns this one, all the way up; the type itself when it is not owned.</summary>
    internal static IEntityType Root(IEntityType type)
    {
        while (type.FindOwnership() is { } own) type = own.PrincipalEntityType;
        return type;
    }

    /// <summary>"ShipToAddress" or "Billing.Address": the names of the owner's properties down to this owned type; "" for a root.</summary>
    internal static string PathOf(IEntityType type)
    {
        var parts = new List<string>();
        for (var t = type; t.FindOwnership() is { } own; t = own.PrincipalEntityType) parts.Insert(0, own.PrincipalToDependent!.Name);
        return string.Join('.', parts);
    }

    /// <summary>
    /// Every field a change to a row of <paramref name="root"/> can show: its own properties, those of its owned types (nested too)
    /// and of its single-level complex types, by path. Shadow properties are in it; callers drop them as they do for plain fields.
    /// </summary>
    internal static IEnumerable<Field> Of(IEntityType root)
    {
        foreach (var p in root.GetProperties()) yield return new(p.Name, p, p.PropertyInfo);
        foreach (var c in root.GetComplexProperties().Where(c => !c.IsCollection && !c.ComplexType.IsMappedToJson() && !c.ComplexType.GetComplexProperties().Any())) // JSON and nested ones are not shown
            foreach (var p in c.ComplexType.GetProperties()) yield return new($"{c.Name}.{p.Name}", p, p.PropertyInfo);
        foreach (var owned in OwnedBelow(root))
            foreach (var p in owned.GetProperties().Where(p => !owned.FindOwnership()!.Properties.Contains(p)))
                yield return new($"{PathOf(owned)}.{p.Name}", p, p.PropertyInfo);
    }

    /// <summary>The owned types shown as parts of this row, nearest first.</summary>
    internal static IEnumerable<IEntityType> OwnedBelow(IEntityType owner)
    {
        foreach (var n in owner.GetNavigations().Where(n => n.TargetEntityType.IsOwned() && n.ForeignKey.IsOwnership && IsNested(n.TargetEntityType)))
        {
            yield return n.TargetEntityType;
            foreach (var deeper in OwnedBelow(n.TargetEntityType)) yield return deeper;
        }
    }

    internal static bool IsNestedPath(string field) => field.Contains('.');

    /// <summary>
    /// The property at a path ("Price", "ShipToAddress.Street") of a row: a field of an owned or complex type is reached through
    /// the owner's entry. Null when the owned row does not exist (nothing is stored there).
    /// </summary>
    internal static Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry? PropertyAt(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, string path)
    {
        var parts = path.Split('.');
        var at = entry;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (at.Metadata.FindComplexProperty(parts[i]) is not null) return at.ComplexProperty(parts[i]).Property(parts[^1]);
            if (at.Reference(parts[i]).TargetEntry is not { } next) return null;
            at = next;
        }
        return at.Property(parts[^1]);
    }
}
