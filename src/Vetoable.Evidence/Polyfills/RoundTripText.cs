#if NETSTANDARD2_0
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Vetoable;

/// <summary>
/// double.ToString("R") and float.ToString("R") as .NET Core 3.0 and later write them, for the netstandard2.0 build. The .NET Framework
/// writes "R" differently (it tries 15 digits, then 17: 1/3 is "0.33333333333333331" there, "0.3333333333333333" on .NET 10), and
/// the value-to-text rule must give one text on both, or one diff has two fingerprints. So the digits are worked out here with
/// whole numbers, using neither the runtime's formatting nor its parsing: the fewest significant digits that read back as the same
/// value, the nearest such number when there are several, laid out the way .NET 10 lays them out. ValueTextTests compares this
/// with .NET 10 on random values, and NumberTextVectorsTests with .NET 10's frozen answers for every power of two, its
/// neighbours and the values at the edge of an interval, on .NET Framework too.
/// </summary>
internal static class RoundTripText
{
    public static string Double(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsInfinity(d)) return d > 0 ? "Infinity" : "-Infinity";
        var bits = BitConverter.DoubleToInt64Bits(d);
        var (exponent, fraction) = ((int)((bits >> 52) & 0x7FF), bits & 0xFFFFFFFFFFFFFL);
        var (m, k) = exponent == 0 ? (fraction, -1074) : (fraction | (1L << 52), exponent - 1075);
        return Write(bits < 0, m, k, narrowBelow: fraction == 0 && exponent > 1, maxDigits: 17, scientificFrom: 17);
    }

    public static string Single(float f)
    {
        if (float.IsNaN(f)) return "NaN";
        if (float.IsInfinity(f)) return f > 0 ? "Infinity" : "-Infinity";
        var bits = BitConverter.ToInt32(BitConverter.GetBytes(f), 0);
        var (exponent, fraction) = ((bits >> 23) & 0xFF, bits & 0x7FFFFF);
        var (m, k) = exponent == 0 ? (fraction, -149) : (fraction | (1 << 23), exponent - 150);
        return Write(bits < 0, m, k, narrowBelow: fraction == 0 && exponent > 1, maxDigits: 9, scientificFrom: 9);
    }

    /// <summary>The value m·2^k, written with the fewest digits that parse back to it.</summary>
    /// <param name="narrowBelow">m is a power of two above the smallest exponent: the next value below is half as far as the next above.</param>
    private static string Write(bool negative, long m, int k, bool narrowBelow, int maxDigits, int scientificFrom)
    {
        var sign = negative ? "-" : "";
        if (m == 0) return sign + "0";

        // The value exactly, as a decimal: exact · 10^q0.
        var (exact, q0) = k >= 0 ? (new BigInteger(m) << k, 0) : (m * BigInteger.Pow(5, -k), k);
        var length = exact.ToString(CultureInfo.InvariantCulture).Length;

        // Everything that parses back to the value lies between the midpoints to its neighbours, in units of 2^(k-2):
        // the value is 4m, the midpoint above 4m+2, the one below 4m-2 (4m-1 when the neighbour below is half as far).
        // A midpoint itself parses to the value only when m is even (round half to even).
        var (above, below, inclusive) = (4 * (BigInteger)m + 2, 4 * (BigInteger)m - (narrowBelow ? 1 : 2), m % 2 == 0);

        bool Inside(BigInteger c, int q)
        {
            var (lo, hi) = (Compare(c, q, below, k - 2), Compare(c, q, above, k - 2));
            return (lo > 0 || inclusive && lo == 0) && (hi < 0 || inclusive && hi == 0);
        }

        // With each number of digits there are two candidates: the exact value cut off after that many digits, and that plus
        // one in the last place. The nearer of the two is not always the one that reads back: just above a power of two the
        // gap below is half the gap above, so the nearer one can lie below the interval while the other lies inside it. The
        // first number of digits with a candidate inside wins; of two inside, the nearer to the exact value, and the even one
        // when they are equally near.
        for (var digits = 1; digits <= maxDigits; digits++)
        {
            var drop = length - digits;
            if (drop <= 0) return sign + Layout(exact, q0, scientificFrom);
            var divisor = BigInteger.Pow(10, drop);
            var down = BigInteger.DivRem(exact, divisor, out var rest);
            var (up, q) = (down + 1, q0 + drop);
            var (downInside, upInside) = (Inside(down, q), Inside(up, q));
            if (!downInside && !upInside) continue;
            var half = (rest * 2).CompareTo(divisor);
            var takeUp = downInside && upInside ? half > 0 || half == 0 && !down.IsEven : upInside;
            return sign + Layout(takeUp ? up : down, q, scientificFrom);
        }
        throw new InvalidOperationException("No round-trip text found; a value of this type always has one.");
    }

    /// <summary>The sign of c·10^q − w·2^a, in whole numbers.</summary>
    private static int Compare(BigInteger c, int q, BigInteger w, int a)
    {
        var left = c * BigInteger.Pow(10, Math.Max(q, 0)) * BigInteger.Pow(2, Math.Max(-a, 0));
        var right = w * BigInteger.Pow(2, Math.Max(a, 0)) * BigInteger.Pow(10, Math.Max(-q, 0));
        return left.CompareTo(right);
    }

    /// <summary>
    /// .NET 10's layout of shortest digits (its "G" with the type's round-trip digit count, 17 or 9): plain from 10^-4 up to below
    /// 10^<paramref name="scientificFrom"/>, otherwise one digit, the rest after a point, and "E+17" / "E-05" (at least two exponent digits).
    /// </summary>
    private static string Layout(BigInteger c, int q, int scientificFrom)
    {
        var digits = c.ToString(CultureInfo.InvariantCulture).TrimEnd('0');
        q += c.ToString(CultureInfo.InvariantCulture).Length - digits.Length;
        var exponent = q + digits.Length - 1; // of the first digit
        var b = new StringBuilder();
        if (exponent >= scientificFrom || exponent < -4)
        {
            b.Append(digits[0]);
            if (digits.Length > 1) b.Append('.').Append(digits, 1, digits.Length - 1);
            b.Append('E').Append(exponent < 0 ? '-' : '+').Append(Math.Abs(exponent).ToString("00", CultureInfo.InvariantCulture));
        }
        else if (exponent < 0) b.Append("0.").Append('0', -exponent - 1).Append(digits);
        else if (digits.Length <= exponent + 1) b.Append(digits).Append('0', exponent + 1 - digits.Length);
        else b.Append(digits, 0, exponent + 1).Append('.').Append(digits, exponent + 1, digits.Length - exponent - 1);
        return b.ToString();
    }
}
#endif
