using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0003, ADR 0019 §1: how a value reads in a change. One closed set of types, each in one invariant form people and the
/// fingerprint can rely on; anything else is refused, and a value Vetoable cannot show says only its type.
/// </summary>
public class ValueTextTests
{
    public static TheoryData<object, string> Shown => new()
    {
        { "text", "text" }, { true, "true" }, { false, "false" }, { 'x', "x" },
        { 1.2300m, "1.23" }, { 100m, "100" }, { 0.1 + 0.2, "0.30000000000000004" }, { 0.1f, "0.1" }, { 1e-7f, "1E-07" },
        { new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc), "2027-03-01T12:00:00.0000000Z" },
        { new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Unspecified), "2027-03-01T12:00:00.0000000" },
        { new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.FromHours(-5)), "2027-03-01T12:00:00.0000000-05:00" },
        { new DateOnly(2027, 3, 1), "2027-03-01" }, { new TimeOnly(9, 5, 7), "09:05:07.0000000" },
        { new TimeSpan(1, 2, 3, 4), "1.02:03:04" }, { Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff"), "6f9619ff-8b86-d011-b42d-00c04fc964ff" },
        { DayOfWeek.Friday, "Friday" }, { (byte)7, "7" }, { -12L, "-12" }, { ulong.MaxValue, "18446744073709551615" },
        { new byte[] { 1, 2 }, "sha256:a12871fee210fb8619291eaea194581cbd2531e4b23759d225f6806923f63222 (2 bytes)" },
        { new List<int> { 1, 2 }, "[\"1\",\"2\"]" }, { new[] { "a", null as string }, "[\"a\",null]" },
    };

    [Theory, MemberData(nameof(Shown))]
    public void Each_value_reads_in_its_one_invariant_form(object value, string text)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // a server's own culture never shows
        try { Assert.Equal(text, DiffCapture.Format(value)); }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void Nothing_is_null_and_any_other_type_is_refused()
    {
        Assert.Null(DiffCapture.Format(null));
        Assert.Equal("Values of type Uri cannot be shown in a change. Map the property to a simple type with a ValueConverter.",
            Assert.Throws<VetoableException>(() => DiffCapture.Format(new Uri("https://x.test"))).Message);
        Assert.Throws<VetoableException>(() => DiffCapture.Format(new List<Uri>()));
    }

    public sealed class Shape
    {
        public int Id { get; set; }
        public int OwnerId { get; set; }
        public Shape? Owner { get; set; }
        public List<string> Tags { get; set; } = [];
        public decimal Price { get; set; }
        public TimeSpan? Wait { get; set; }
    }

    private sealed class Db(DbContextOptions<Db> o) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<Shape>().Property(s => s.Price).HasConversion<double>();
        }
    }

    private static IProperty P(string name) =>
        new Db(new DbContextOptionsBuilder<Db>().UseSqlite("DataSource=:memory:").Options).Model.FindEntityType(typeof(Shape))!.FindProperty(name)!;

    [Fact]
    public void Keys_foreign_keys_and_simple_values_are_shown_and_a_hidden_one_would_say_only_its_type()
    {
        Assert.False(DiffCapture.IsOpaque(P("Id")));
        Assert.False(DiffCapture.IsOpaque(P("OwnerId")));
        Assert.False(DiffCapture.IsOpaque(P("Wait")));
        Assert.False(DiffCapture.IsOpaque(P("Tags")));
        Assert.Equal("(changed, not shown: type List)", DiffCapture.ChangedNotShown(P("Tags")));
        Assert.Equal("(not shown: type TimeSpan)", DiffCapture.NotShown(P("Wait")));
        Assert.Null(DiffCapture.Text(P("Wait"), null));
        Assert.Equal("12.5", DiffCapture.Text(P("Price"), 12.5m)); // through its converter: the stored double
        Assert.Equal(typeof(double), DiffCapture.ProviderType(P("Price")));
        Assert.Equal(12.5, DiffCapture.Provider(P("Price"), 12.5m));
        Assert.Null(DiffCapture.Provider(P("Price"), null));
    }

    [Fact]
    public void Collections_of_simple_values_are_shown_and_text_and_bytes_are_not_collections()
    {
        Assert.True(DiffCapture.IsSupported(typeof(List<int>)));
        Assert.True(DiffCapture.IsSupported(typeof(int[])));
        Assert.True(DiffCapture.IsSupported(typeof(IEnumerable<DayOfWeek?>)));
        Assert.True(DiffCapture.IsSupported(typeof(string)));
        Assert.True(DiffCapture.IsSupported(typeof(byte[])));
        Assert.False(DiffCapture.IsSupported(typeof(List<Uri>)));
        Assert.False(DiffCapture.IsSupported(typeof(Uri)));
        Assert.False(DiffCapture.IsSupported(typeof(object)));
    }
}
