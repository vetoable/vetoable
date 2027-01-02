using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Vetoable;

/// <summary>
/// The canonical text that version 2 of the fingerprint and of the audit hash is taken from (ADR 0029 §2). Written here, by hand,
/// so that no serializer's defaults decide a hash: JSON without white space, members in the order the caller gives, strings with
/// exactly the escapes below, whole numbers, no Unicode normalisation.
/// </summary>
internal static class CanonicalText
{
    public const string Null = "null";

    /// <summary>
    /// A JSON string: <c>\"</c>, <c>\\</c>, <c>\b \t \n \f \r</c>, any other character below U+0020 as <c>\u00xx</c>, a surrogate that is
    /// not half of a pair as <c>\udxxx</c> (lower-case hex); every other character as itself. Null is <c>null</c>.
    /// </summary>
    public static string String(string? value)
    {
        if (value is null) return Null;
        var b = new StringBuilder(value.Length + 2).Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"': b.Append("\\\""); break;
                case '\\': b.Append("\\\\"); break;
                case '\b': b.Append("\\b"); break;
                case '\t': b.Append("\\t"); break;
                case '\n': b.Append("\\n"); break;
                case '\f': b.Append("\\f"); break;
                case '\r': b.Append("\\r"); break;
                default:
                    if (c < 0x20) Escape(b, c);
                    else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) b.Append(c).Append(value[++i]);
                    else if (char.IsSurrogate(c)) Escape(b, c); // alone: UTF-8 has no bytes for it, and two different ones must not hash alike
                    else b.Append(c);
                    break;
            }
        }
        return b.Append('"').ToString();
    }

    private static void Escape(StringBuilder b, char c) => b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));

    /// <summary>A whole number in decimal: no sign for zero or more, no leading zero, no exponent.</summary>
    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Bool(bool value) => value ? "true" : "false";

    /// <summary>An array of values that are already canonical text.</summary>
    public static string Array(IEnumerable<string> written) => "[" + string.Join(",", written) + "]";

    /// <summary>An object: its members in the order given, each value already canonical text.</summary>
    public static string Object(params (string Key, string Written)[] members) =>
        "{" + string.Join(",", members.Select(m => String(m.Key) + ":" + m.Written)) + "}";

    /// <summary>SHA-256 of the UTF-8 bytes, as 64 lower-case hex digits.</summary>
    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(text)));

    /// <summary>A time in UTC as <c>yyyy-MM-ddTHH:mm:ss.ffffffZ</c>: always six fractional digits (whole microseconds).</summary>
    public static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>Strict UTF-8: the writer never hands it a lone surrogate, and it must never replace a character silently.</summary>
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
}
