using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text.Json;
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

    /// <summary>The closed set of value types (ADR 0003). Anything else is an error, never ToString().</summary>
    internal static string? Format(object? v) => v switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        char c => c.ToString(),
        decimal d => (d / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture), // no trailing zeros, full precision
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture), // kind kept: never shifted by the server's zone
        DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan ts => ts.ToString("c", CultureInfo.InvariantCulture),
        Guid g => g.ToString(),
        Enum e => e.ToString(),
        byte or sbyte or short or ushort or int or uint or long or ulong => ((IFormattable)v).ToString(null, CultureInfo.InvariantCulture),
        byte[] bytes => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))} ({bytes.Length} bytes)",
        IEnumerable seq when ElementType(v.GetType()) is { } el && IsScalar(el) => JsonSerializer.Serialize(seq.Cast<object?>().Select(Format)),
        _ => throw new VetoableException($"Values of type {v.GetType().Name} cannot be shown in a change. Map the property to a simple type with a ValueConverter."),
    };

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
    internal static bool IsSupported(Type t) => IsScalar(t) || ElementType(t) is { } el && IsScalar(el);

    private static bool IsScalar(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        return t.IsEnum || t == typeof(string) || t == typeof(bool) || t == typeof(char) || t == typeof(decimal) || t == typeof(double)
               || t == typeof(float) || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly) || t == typeof(TimeOnly)
               || t == typeof(TimeSpan) || t == typeof(Guid) || t == typeof(byte[]) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(short)
               || t == typeof(ushort) || t == typeof(int) || t == typeof(uint) || t == typeof(long) || t == typeof(ulong);
    }

    private static Type? ElementType(Type t) =>
        t == typeof(string) || t == typeof(byte[]) ? null
        : t.GetInterfaces().Append(t).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
}
