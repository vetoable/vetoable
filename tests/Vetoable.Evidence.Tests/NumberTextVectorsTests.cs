using System.Globalization;
using System.Numerics;
using System.Text;

namespace Vetoable.Evidence.Tests;

/// <summary>
/// ADR 0034 §3: the texts .NET 10 writes for the numbers where a shortest-digits algorithm goes wrong first, frozen in
/// Vectors/number-text.txt so that the run on .NET Framework, which has no .NET 10 to ask, checks them too. On .NET 10 the file is
/// also compared with what the runtime writes today, so it cannot drift from the truth.
/// Doubles and floats: every power of two (subnormals included) with the value just below and just above it, the smallest and
/// the largest values, and the pairs of neighbours whose midpoint is a short decimal (1e23, 7e22, ...: such a decimal reads back
/// as the neighbour with the even mantissa only, so it is the text of that one and not of the other).
/// Decimals: zero and negative zero at every scale, trailing zeros, the ends of the range, and 2 000 random values.
/// To accept a change made on purpose: VETOABLE_UPDATE_NUMBER_TEXT=1 dotnet test tests/Vetoable.Evidence.Tests --filter NumberTextVectorsTests
/// </summary>
public class NumberTextVectorsTests
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static IEnumerable<long> DoubleBits()
    {
        var seen = new HashSet<long>();
        IEnumerable<long> Around(long bits) => new[] { bits - 1, bits, bits + 1 };
        var all = new List<long>();
        for (var i = 0; i < 52; i++) all.AddRange(Around(1L << i));                       // subnormal powers of two: 2^-1074 .. 2^-1023
        for (var e = 1L; e <= 2046; e++) all.AddRange(Around(e << 52));                    // 2^-1022 .. 2^1023
        all.AddRange([0x7FEFFFFFFFFFFFFF, 0x7FEFFFFFFFFFFFFE, 0x000FFFFFFFFFFFFF, 2, 3]); // the largest, the largest subnormal, the smallest
        // A decimal c·10^q that is exactly the midpoint of two neighbours: c·5^q is odd and has 54 bits. The neighbours are
        // (c·5^q − 1)/2 and (c·5^q + 1)/2 at the exponent q + 1.
        for (var q = 1; q <= 22; q++)
        {
            var five = BigInteger.Pow(5, q);
            var (lo, hi) = (BigInteger.Divide(BigInteger.One << 53, five) + 1, BigInteger.Divide((BigInteger.One << 54) - 1, five));
            foreach (var c in Ends(lo, hi))
            {
                var below = (long)((c * five - 1) / 2);
                var bits = ((long)(q + 1 + 1075) << 52) | (below - (1L << 52));
                all.AddRange(Around(bits)); all.Add(bits + 2);
            }
        }
        foreach (var b in all) if (b > 0 && b < 0x7FF0000000000000 && seen.Add(b)) yield return b;
    }

    public static IEnumerable<int> SingleBits()
    {
        var seen = new HashSet<int>();
        IEnumerable<int> Around(int bits) => new[] { bits - 1, bits, bits + 1 };
        var all = new List<int>();
        for (var i = 0; i < 23; i++) all.AddRange(Around(1 << i));
        for (var e = 1; e <= 254; e++) all.AddRange(Around(e << 23));
        all.AddRange([0x7F7FFFFF, 0x7F7FFFFE, 0x007FFFFF, 2, 3]);
        for (var q = 1; q <= 10; q++)
        {
            var five = BigInteger.Pow(5, q);
            var (lo, hi) = (BigInteger.Divide(BigInteger.One << 24, five) + 1, BigInteger.Divide((BigInteger.One << 25) - 1, five));
            foreach (var c in Ends(lo, hi))
            {
                var below = (int)((c * five - 1) / 2);
                var bits = ((q + 1 + 150) << 23) | (below - (1 << 23));
                all.AddRange(Around(bits)); all.Add(bits + 2);
            }
        }
        foreach (var b in all) if (b > 0 && b < 0x7F800000 && seen.Add(b)) yield return b;
    }

    /// <summary>The odd numbers at both ends of a range, up to eight from each end.</summary>
    private static IEnumerable<BigInteger> Ends(BigInteger lo, BigInteger hi)
    {
        if (lo.IsEven) lo += 1;
        if (hi.IsEven) hi -= 1;
        var list = new List<BigInteger>();
        for (var (c, n) = (lo, 0); c <= hi && n < 8; c += 2, n++) list.Add(c);
        for (var (c, n) = (hi, 0); c >= lo && n < 8; c -= 2, n++) if (!list.Contains(c)) list.Add(c);
        return list;
    }

    public static IEnumerable<decimal> Decimals()
    {
        for (byte scale = 0; scale <= 28; scale++)
        {
            yield return new decimal(0, 0, 0, false, scale);
            yield return new decimal(0, 0, 0, true, scale);      // negative zero
            yield return new decimal(1, 0, 0, false, scale);
            yield return new decimal(1, 0, 0, true, scale);
            yield return new decimal(1000, 0, 0, false, scale);  // trailing zeros at this scale
            yield return new decimal(-1, -1, -1, false, scale);  // all 96 bits
            yield return new decimal(-1, -1, -1, true, scale);
            yield return new decimal(1_000_000_000, 0, 0, true, scale);
            yield return new decimal(500, 0, 1, false, scale);
        }
        foreach (var d in new[] { decimal.MaxValue, decimal.MinValue, decimal.One, decimal.MinusOne, 86.40m, 0.10m, -0.0m, 1m / 3, 2m / 3, -1m / 7, 79228162514264337593543950335m / 3 }) yield return d;
        var random = new Random(34);
        for (var i = 0; i < 2000; i++)
        {
            var (lo, mid, hi) = (random.Next(4)) switch
            {
                0 => (random.Next(100_000) * 100, 0, 0),                                     // small, trailing zeros
                1 => (random.Next(int.MinValue, int.MaxValue), random.Next(int.MinValue, int.MaxValue), 0),
                2 => (random.Next(int.MinValue, int.MaxValue), random.Next(int.MinValue, int.MaxValue), random.Next(int.MinValue, int.MaxValue)),
                _ => (random.Next(int.MinValue, int.MaxValue), 0, 0),
            };
            yield return new decimal(lo, mid, hi, random.Next(2) == 0, (byte)random.Next(29));
        }
    }

    private static double Double(long bits) => BitConverter.Int64BitsToDouble(bits);
    private static float Single(int bits) => BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);

    private static IEnumerable<(string Key, object Value)> Cases()
    {
        foreach (var b in DoubleBits()) { yield return ("d " + b.ToString("X16", Invariant), Double(b)); yield return ("d -" + b.ToString("X16", Invariant), -Double(b)); }
        foreach (var b in SingleBits()) { yield return ("f " + b.ToString("X8", Invariant), Single(b)); yield return ("f -" + b.ToString("X8", Invariant), -Single(b)); }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in Decimals())
        {
            var key = "m " + string.Join(",", decimal.GetBits(m).Select(p => p.ToString("X8", Invariant)));
            if (seen.Add(key)) yield return (key, m);
        }
    }

    private const string Resource = "Vectors.number-text.txt";

#if NET
    /// <summary>What .NET 10 itself writes: "R" for double and float, and the shared expression of the rule for decimal.</summary>
    private static string Net10(object value) => value switch
    {
        double d => d.ToString("R", Invariant),
        float f => f.ToString("R", Invariant),
        decimal m => (m / 1.000000000000000000000000000000000m).ToString(Invariant),
        _ => throw new InvalidOperationException(),
    };

    [Fact]
    public void The_file_is_what_net10_writes_today()
    {
        var text = new StringBuilder();
        foreach (var (key, value) in Cases()) text.Append(key).Append(' ').Append(Net10(value)).Append('\n');
        var file = Path.Combine(BuildUnderTest.Repo(), "tests", "Vetoable.Evidence.Tests", "Vectors", "number-text.txt");
        if (Environment.GetEnvironmentVariable("VETOABLE_UPDATE_NUMBER_TEXT") == "1")
        {
            Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")), "The file is updated on a developer's machine and committed; CI only compares.");
            File.WriteAllText(file, text.ToString(), new UTF8Encoding(false));
            return;
        }
        Assert.Equal(text.ToString(), File.ReadAllText(file).Replace("\r\n", "\n"));
    }
#endif

    /// <summary>Runs on every target: the netstandard2.0 build writes each frozen value as .NET 10 wrote it.</summary>
    [Fact]
    public void Every_frozen_number_is_written_as_net10_wrote_it()
    {
        var frozen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in BuildUnderTest.Resource(Resource).Split('\n'))
        {
            var l = line.TrimEnd('\r');
            if (l.Length == 0) continue;
            var cut = l.LastIndexOf(' ');
            frozen.Add(l.Substring(0, cut), l.Substring(cut + 1));
        }
        var wrong = new List<string>();
        var count = 0;
        foreach (var (key, value) in Cases())
        {
            count++;
            Assert.True(frozen.TryGetValue(key, out var expected), $"No frozen text for {key}.");
            var actual = DiffValueText.Format(value);
            if (actual != expected) wrong.Add($"{key}: expected {expected}, was {actual}");
        }
        Assert.Equal(frozen.Count, count);
        Assert.True(count > 15_000, $"only {count} cases");
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {count} differ:\n{string.Join("\n", wrong.Take(40))}");
    }
}
