using System.Diagnostics;

namespace Vetoable.Evidence.Tests;

/// <summary>
/// ADR 0034 §3: the value-to-text rule of the netstandard2.0 build writes what the net10.0 build writes. The answers below are .NET
/// 10's (a test asserts that on .NET 10); on .NET Framework they are the check that its own "R" was not used.
/// </summary>
public class ValueTextTests
{
    public enum Colour { Red, DarkBlue }

    [Fact]
    public void Each_type_of_the_closed_set_has_its_text()
    {
        Assert.Null(DiffValueText.Format(null));
        Assert.Equal("Zoë", DiffValueText.Format("Zoë"));
        Assert.Equal("true", DiffValueText.Format(true));
        Assert.Equal("x", DiffValueText.Format('x'));
        Assert.Equal("86.4", DiffValueText.Format(86.40m));
        Assert.Equal("100", DiffValueText.Format(100m));
        Assert.Equal("0.0000000000000000000000000001", DiffValueText.Format(0.0000000000000000000000000001m));
        Assert.Equal("79228162514264337593543950335", DiffValueText.Format(decimal.MaxValue));
        Assert.Equal("2026-12-23T09:14:03.4821170Z", DiffValueText.Format(new DateTime(2026, 12, 23, 9, 14, 3, DateTimeKind.Utc).AddTicks(4821170)));
        Assert.Equal("2026-12-23T09:14:03.0000000", DiffValueText.Format(new DateTime(2026, 12, 23, 9, 14, 3, DateTimeKind.Unspecified)));
        Assert.Equal("2026-12-23T11:14:03.0000000+02:00", DiffValueText.Format(new DateTimeOffset(2026, 12, 23, 11, 14, 3, TimeSpan.FromHours(2))));
        Assert.Equal("1.02:03:04.0050000", DiffValueText.Format(new TimeSpan(1, 2, 3, 4, 5)));
        Assert.Equal("5f0c2b1e-8a43-4c7e-9d10-3b6f2a7c4e01", DiffValueText.Format(Guid.Parse("5F0C2B1E-8A43-4C7E-9D10-3B6F2A7C4E01")));
        Assert.Equal("DarkBlue", DiffValueText.Format(Colour.DarkBlue));
        Assert.Equal("-12", DiffValueText.Format((sbyte)-12));
        Assert.Equal("18446744073709551615", DiffValueText.Format(ulong.MaxValue));
        Assert.Equal("-9223372036854775808", DiffValueText.Format(long.MinValue));
        Assert.Equal("sha256:039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81 (3 bytes)", DiffValueText.Format(new byte[] { 1, 2, 3 }));
        Assert.Equal("[\"a\",null,\"Zo\\u00EB\"]", DiffValueText.Format(new List<string?> { "a", null, "Zoë" }));
        Assert.Equal("[\"1\",\"2.5\"]", DiffValueText.Format(new[] { 1m, 2.50m }));
        Assert.Throws<VetoableException>(() => DiffValueText.Format(new object()));
        Assert.True(DiffValueText.IsSupported(typeof(int?)));
        Assert.True(DiffValueText.IsSupported(typeof(List<Colour>)));
        Assert.False(DiffValueText.IsSupported(typeof(object)));
        Assert.False(DiffValueText.IsSupported(typeof(List<object>)));
    }

    /// <summary>.NET 10's "R": the fewest digits that read back, laid out as .NET 10 does. The .NET Framework writes some of these differently.</summary>
    public static TheoryData<double, string> Doubles => new()
    {
        { 0.0, "0" }, { -0.0, "-0" }, { 1.0, "1" }, { -1.5, "-1.5" }, { 0.1, "0.1" }, { 0.1 + 0.2, "0.30000000000000004" },
        { 1.0 / 3, "0.3333333333333333" }, { 2.0 / 3, "0.6666666666666666" }, { 86.4, "86.4" }, { 100, "100" },
        { 1e14, "100000000000000" }, { 1e15, "1000000000000000" }, { 123456789012345, "123456789012345" }, { 1234567890123456, "1234567890123456" },
        { 1e16, "10000000000000000" }, { 1e17, "1E+17" }, { 1.5e17, "1.5E+17" }, { 123456789012345678, "1.2345678901234568E+17" }, { 1e21, "1E+21" }, { 1.5e300, "1.5E+300" }, { 0.0001, "0.0001" }, { 0.00001, "1E-05" }, { 0.000123, "0.000123" },
        { 1.2345e-7, "1.2345E-07" }, { double.MaxValue, "1.7976931348623157E+308" }, { double.Epsilon, "5E-324" }, { -double.Epsilon, "-5E-324" },
        { 2.2250738585072014E-308, "2.2250738585072014E-308" }, { 2.225073858507201E-308, "2.225073858507201E-308" },
        { 9007199254740993, "9007199254740992" }, { 4.35, "4.35" }, { 5e-324 * 3, "1.5E-323" }, { 0.3, "0.3" }, { 100.0 / 3, "33.333333333333336" },
        { double.NaN, "NaN" }, { double.PositiveInfinity, "Infinity" }, { double.NegativeInfinity, "-Infinity" },
    };

    [Theory, MemberData(nameof(Doubles))]
    public void A_double_is_written_as_net10_writes_it(double value, string text)
    {
        Assert.Equal(text, DiffValueText.Format(value));
#if NET
        Assert.Equal(value.ToString("R", System.Globalization.CultureInfo.InvariantCulture), text);
#endif
    }

    public static TheoryData<float, string> Floats => new()
    {
        { 0f, "0" }, { -0f, "-0" }, { 0.1f, "0.1" }, { 1f / 3, "0.33333334" }, { 16777216f, "16777216" }, { 1e6f, "1000000" },
        { 1e7f, "10000000" }, { 12345678f, "12345678" }, { 123456789f, "123456790" }, { 1e9f, "1E+09" }, { 0.0001f, "0.0001" }, { 0.00001f, "1E-05" }, { float.MaxValue, "3.4028235E+38" },
        { float.Epsilon, "1E-45" }, { 1.17549435E-38f, "1.1754944E-38" }, { 86.4f, "86.4" }, { float.NaN, "NaN" }, { float.NegativeInfinity, "-Infinity" },
    };

    [Theory, MemberData(nameof(Floats))]
    public void A_float_is_written_as_net10_writes_it(float value, string text)
    {
        Assert.Equal(text, DiffValueText.Format(value));
#if NET
        Assert.Equal(value.ToString("R", System.Globalization.CultureInfo.InvariantCulture), text);
#endif
    }

#if NET
    /// <summary>Random bit patterns: every exponent, subnormals, both signs. Only where .NET 10's own "R" is there to compare with.</summary>
    [Fact]
    public void Random_doubles_and_floats_are_written_as_net10_writes_them()
    {
        var random = new Random(34);
        var watch = Stopwatch.StartNew();
        var buffer = new byte[8];
        for (var i = 0; i < 100_000; i++)
        {
            random.NextBytes(buffer);
            var d = BitConverter.ToDouble(buffer, 0);
            Assert.Equal(d.ToString("R", System.Globalization.CultureInfo.InvariantCulture), DiffValueText.Format(d));
            var f = BitConverter.ToSingle(buffer, 0);
            Assert.Equal(f.ToString("R", System.Globalization.CultureInfo.InvariantCulture), DiffValueText.Format(f));
            var near = Math.Round(random.NextDouble() * Math.Pow(10, random.Next(-8, 20)), random.Next(0, 6)); // values people type
            Assert.Equal(near.ToString("R", System.Globalization.CultureInfo.InvariantCulture), DiffValueText.Format(near));
        }
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(2), $"took {watch.Elapsed}");
    }

    /// <summary>
    /// Mantissas with few bits set, and their neighbours: powers of two and values beside them, where the gap below is half the
    /// gap above and the nearest short number is not always the one that reads back. Every exponent, both signs.
    /// </summary>
    [Fact]
    public void Random_doubles_and_floats_with_few_bits_set_are_written_as_net10_writes_them()
    {
        var random = new Random(3434);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 300_000; i++)
        {
            long mantissa = 0;
            for (var n = random.Next(0, 4); n > 0; n--) mantissa |= 1L << random.Next(52);
            if (random.Next(4) == 0) mantissa = ~mantissa & 0xFFFFFFFFFFFFFL;             // few bits clear: just below a power of two
            var bits = ((long)random.Next(0, 2047) << 52 | mantissa) + random.Next(-2, 3); // and the values beside it
            if (random.Next(2) == 0) bits |= long.MinValue;
            var d = BitConverter.Int64BitsToDouble(bits);
            Assert.Equal(d.ToString("R", System.Globalization.CultureInfo.InvariantCulture), DiffValueText.Format(d));

            var small = 0;
            for (var n = random.Next(0, 4); n > 0; n--) small |= 1 << random.Next(23);
            if (random.Next(4) == 0) small = ~small & 0x7FFFFF;
            var bits32 = (random.Next(0, 255) << 23 | small) + random.Next(-2, 3);
            if (random.Next(2) == 0) bits32 |= int.MinValue;
            var f = BitConverter.Int32BitsToSingle(bits32);
            Assert.Equal(f.ToString("R", System.Globalization.CultureInfo.InvariantCulture), DiffValueText.Format(f));
        }
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(3), $"took {watch.Elapsed}");
    }
#endif
}
