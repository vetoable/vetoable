#if NETSTANDARD2_0
// The API gaps of the moved files on netstandard2.0, closed without touching those files: a C# 14 extension member lets a static
// call such as Convert.ToHexStringLower(...) bind to a method here. Each one does exactly what the .NET 10 method does for the
// arguments Vetoable passes; PolyfillTests (tests/Vetoable.Evidence.Tests) compares them with the real ones.
using System.Security.Cryptography;

namespace Vetoable;

internal static class Polyfills
{
    private const string Hex = "0123456789abcdef";

    extension(Convert)
    {
        /// <summary>Two lower-case hex digits per byte, no separator: Convert.ToHexStringLower of .NET 9.</summary>
        public static string ToHexStringLower(byte[] bytes)
        {
            var chars = new char[bytes.Length * 2];
            for (var i = 0; i < bytes.Length; i++) (chars[2 * i], chars[2 * i + 1]) = (Hex[bytes[i] >> 4], Hex[bytes[i] & 15]);
            return new string(chars);
        }
    }

    extension(SHA256)
    {
        /// <summary>SHA-256 of the bytes: SHA256.HashData of .NET 5.</summary>
        public static byte[] HashData(byte[] source)
        {
            using var sha = SHA256.Create();
            return sha.ComputeHash(source);
        }
    }

    extension(string s)
    {
        /// <summary>string.StartsWith(char) of .NET Core 2.0: the first character, ordinal; false for "".</summary>
        public bool StartsWith(char c) => s.Length > 0 && s[0] == c;

        /// <summary>string.Contains(char) of .NET Core 2.1: ordinal.</summary>
        public bool Contains(char c) => s.IndexOf(c) >= 0;

        /// <summary>string.Contains(char, StringComparison) of .NET Core 2.1.</summary>
        public bool Contains(char c, StringComparison comparison) =>
            comparison == StringComparison.Ordinal ? s.IndexOf(c) >= 0 : s.IndexOf(c.ToString(), comparison) >= 0;
    }

    extension<T>(IEnumerable<T> source)
    {
        /// <summary>Enumerable.Order of .NET 7: a stable sort by the element itself.</summary>
        public IOrderedEnumerable<T> Order(IComparer<T>? comparer = null) => source.OrderBy(x => x, comparer);
    }
}
#endif
