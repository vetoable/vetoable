using System.Collections;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Vetoable;

/// <summary>
/// The value-to-text rule (ADR 0003, ADR 0034 §3): how a value the database stores is written in a diff, as a field's before and
/// after and as a part of a row's key. One closed set of types, each with one invariant text; anything else is refused, never
/// ToString(). An adapter formats the value its provider stores (after any converter), so two adapters that store the same value
/// write the same text, and one diff has one fingerprint. The netstandard2.0 build writes the same text as the net10.0 build, on
/// .NET Framework too (doubles and floats included, which the .NET Framework's own "R" writes differently).
/// </summary>
public static class DiffValueText
{
    /// <summary>The text of <paramref name="value"/>; null for null. A type outside the closed set is a <see cref="VetoableException"/>.</summary>
    public static string? Format(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        char c => c.ToString(),
        decimal d => (d / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture), // no trailing zeros, full precision
        double d => RoundTrip(d),
        float f => RoundTrip(f),
        DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture), // kind kept: never shifted by the server's zone
        DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
#if NET6_0_OR_GREATER
        DateOnly d => d.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("O", CultureInfo.InvariantCulture),
#endif
        TimeSpan ts => ts.ToString("c", CultureInfo.InvariantCulture),
        Guid g => g.ToString(),
        Enum e => e.ToString(),
        byte or sbyte or short or ushort or int or uint or long or ulong => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        byte[] bytes => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))} ({bytes.Length} bytes)",
        IEnumerable seq when ElementType(value.GetType()) is { } el && IsScalar(el) => JsonSerializer.Serialize(seq.Cast<object?>().Select(Format)),
        _ => throw new VetoableException($"Values of type {value.GetType().Name} cannot be shown in a change. Map the property to a simple type with a ValueConverter."),
    };

    /// <summary>Whether values of this (provider) type have a text: the scalars of the closed set, and collections of them.</summary>
    public static bool IsSupported(Type type) => IsScalar(type) || ElementType(type) is { } el && IsScalar(el);

    private static bool IsScalar(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        return t.IsEnum || t == typeof(string) || t == typeof(bool) || t == typeof(char) || t == typeof(decimal) || t == typeof(double)
               || t == typeof(float) || t == typeof(DateTime) || t == typeof(DateTimeOffset)
#if NET6_0_OR_GREATER
               || t == typeof(DateOnly) || t == typeof(TimeOnly)
#endif
               || t == typeof(TimeSpan) || t == typeof(Guid) || t == typeof(byte[]) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(short)
               || t == typeof(ushort) || t == typeof(int) || t == typeof(uint) || t == typeof(long) || t == typeof(ulong);
    }

    private static Type? ElementType(Type t) =>
        t == typeof(string) || t == typeof(byte[]) ? null
        : t.GetInterfaces().Append(t).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];

#if NETSTANDARD2_0
    private static string RoundTrip(double d) => RoundTripText.Double(d);
    private static string RoundTrip(float f) => RoundTripText.Single(f);
#else
    private static string RoundTrip(double d) => d.ToString("R", CultureInfo.InvariantCulture);
    private static string RoundTrip(float f) => f.ToString("R", CultureInfo.InvariantCulture);
#endif
}
