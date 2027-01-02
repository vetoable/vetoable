using System.Reflection;
using System.Security.Cryptography;

namespace Vetoable.Evidence.Tests;

/// <summary>
/// ADR 0034 §2: the polyfills of the netstandard2.0 build do what the .NET 10 methods they stand in for do. Read through reflection
/// (they are internal and exist only in that build) and compared with the real methods where the test runs on .NET 10; on .NET
/// Framework (CI's Windows job) with the answers .NET 10 gave, written down here.
/// </summary>
public class PolyfillTests
{
    private static MethodInfo Polyfill(string name, params Type[] parameters)
    {
        var type = BuildUnderTest.Assembly.GetType("Vetoable.Polyfills", throwOnError: true)!;
        var all = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        return all.SingleOrDefault(m => m.Name == name && !m.IsGenericMethodDefinition && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters))
               ?? throw new InvalidOperationException($"No polyfill {name}; there are: {string.Join(", ", all.Select(m => m.Name))}");
    }

    private static readonly Random Seeded = new(20261223);

    private static byte[] Bytes(int n) { var b = new byte[n]; Seeded.NextBytes(b); return b; }

    [Fact]
    public void Hex_is_two_lower_case_digits_per_byte()
    {
        var hex = Polyfill("ToHexStringLower", typeof(byte[]));
        Assert.Equal("", hex.Invoke(null, [Array.Empty<byte>()]));
        Assert.Equal("00ff10abc7", hex.Invoke(null, [new byte[] { 0x00, 0xff, 0x10, 0xab, 0xc7 }]));
#if NET
        for (var n = 0; n < 200; n++) { var b = Bytes(n); Assert.Equal(Convert.ToHexStringLower(b), hex.Invoke(null, [b])); }
#endif
    }

    [Fact]
    public void Sha256_is_the_hash_of_the_bytes()
    {
        var hash = Polyfill("HashData", typeof(byte[]));
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", Hex((byte[])hash.Invoke(null, [Array.Empty<byte>()])!));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Hex((byte[])hash.Invoke(null, [System.Text.Encoding.ASCII.GetBytes("abc")])!));
#if NET
        for (var n = 0; n < 100; n++) { var b = Bytes(n * 7); Assert.Equal(SHA256.HashData(b), (byte[])hash.Invoke(null, [b])!); }
#endif
    }

    private static string Hex(byte[] b) => string.Concat(b.Select(x => x.ToString("x2")));

    [Theory]
    [InlineData("", '+', false)]
    [InlineData("+1", '+', true)]
    [InlineData("1+", '+', false)]
    [InlineData("é", 'é', true)]
    public void StartsWith_a_char_reads_the_first_character(string s, char c, bool expected)
    {
        Assert.Equal(expected, Polyfill("StartsWith", typeof(string), typeof(char)).Invoke(null, [s, c]));
#if NET
        Assert.Equal(s.StartsWith(c), expected);
#endif
    }

    [Theory]
    [InlineData("pro.Lesson", '.', StringComparison.Ordinal, true)]
    [InlineData("Proposed", '.', StringComparison.Ordinal, false)]
    [InlineData("", '.', StringComparison.Ordinal, false)]
    [InlineData("ABC", 'b', StringComparison.OrdinalIgnoreCase, true)]
    [InlineData("ABC", 'b', StringComparison.Ordinal, false)]
    public void Contains_a_char_is_the_runtimes_answer(string s, char c, StringComparison comparison, bool expected)
    {
        Assert.Equal(expected, Polyfill("Contains", typeof(string), typeof(char), typeof(StringComparison)).Invoke(null, [s, c, comparison]));
        if (comparison == StringComparison.Ordinal) Assert.Equal(expected, Polyfill("Contains", typeof(string), typeof(char)).Invoke(null, [s, c]));
#if NET
        Assert.Equal(s.Contains(c, comparison), expected);
#endif
    }

    [Fact]
    public void Order_sorts_stably_by_the_comparer()
    {
        var order = BuildUnderTest.Assembly.GetType("Vetoable.Polyfills")!.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.Name == "Order" && m.IsGenericMethodDefinition).MakeGenericMethod(typeof(string));
        var words = new[] { "b", "B", "a", "Ä", "A", "ab", "" };
        var sorted = ((IEnumerable<string>)order.Invoke(null, [words, StringComparer.Ordinal])!).ToList();
        Assert.Equal(["", "A", "B", "a", "ab", "b", "Ä"], sorted);
        var ignoringCase = ((IEnumerable<string>)order.Invoke(null, [words, StringComparer.OrdinalIgnoreCase])!).ToList();
        Assert.Equal(["", "a", "A", "ab", "b", "B", "Ä"], ignoringCase); // equal keys keep their order: a stable sort
#if NET
        Assert.Equal(words.Order(StringComparer.Ordinal), sorted);
        Assert.Equal(words.Order(StringComparer.OrdinalIgnoreCase), ignoringCase);
#endif
    }

    /// <summary>Index and Range: the moved files use them on strings only, so they are tested through the public methods that do.</summary>
    [Fact]
    public void Ranges_on_text_cut_where_the_net10_build_cuts()
    {
        Assert.Equal(new RecordRef("Order", "10249"), RecordRef.Parse("Order:10249"));
        Assert.Equal(new RecordRef("Order", "a:b"), RecordRef.Parse("Order:a:b"));
        Assert.Null(RecordRef.Parse(":1"));
        Assert.Null(RecordRef.Parse("Order:"));
        Assert.Equal("pro", PackageAudit.PackageOf("pro.LessonSwitchedOff"));
        Assert.Null(PackageAudit.PackageOf(".x"));
        Assert.Null(PackageAudit.PackageOf("Proposed"));
        Assert.Equal(12, new ChangeSetEvent($"{Guid.Empty}:12", "t", Guid.Empty, new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero), "{}").Version);
    }

    [Fact]
    public void Index_and_Range_do_the_runtimes_arithmetic()
    {
        var index = BuildUnderTest.Assembly.GetType("System.Index", throwOnError: true)!;
        var fromEnd = Activator.CreateInstance(index, 3, true)!;
        Assert.Equal(7, index.GetMethod("GetOffset")!.Invoke(fromEnd, [10]));
        Assert.Equal(true, index.GetProperty("IsFromEnd")!.GetValue(fromEnd));
        Assert.Equal(3, index.GetProperty("Value")!.GetValue(fromEnd));
        Assert.Throws<TargetInvocationException>(() => Activator.CreateInstance(index, -1, false));
        var range = BuildUnderTest.Assembly.GetType("System.Range", throwOnError: true)!;
        var r = Activator.CreateInstance(range, Activator.CreateInstance(index, 2, false), fromEnd)!;
        Assert.Equal((2, 5), range.GetMethod("GetOffsetAndLength")!.Invoke(r, [10]));
        Assert.Throws<TargetInvocationException>(() => range.GetMethod("GetOffsetAndLength")!.Invoke(r, [1]));
#if NET
        Assert.Equal(new Range(2, ^3).GetOffsetAndLength(10), ((int, int))range.GetMethod("GetOffsetAndLength")!.Invoke(r, [10])!);
#endif
    }
}
