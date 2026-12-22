using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0003, ADR 0009 §2-§3: a take-back writes back the text a diff showed, so every value of the closed set of types must come
/// back as exactly the value it was - through a value converter too; anything else is refused, never guessed.
/// </summary>
public class TakeBackValueTests
{
    public enum Level { Low, High }

    public sealed class Everything
    {
        public int Id { get; set; }
        public string? Text { get; set; }
        public bool Flag { get; set; }
        public char Letter { get; set; }
        public decimal Amount { get; set; }
        public decimal Converted { get; set; }
        public double Ratio { get; set; }
        public float Small { get; set; }
        public DateTime At { get; set; }
        public DateTimeOffset AtOffset { get; set; }
        public DateOnly Day { get; set; }
        public TimeOnly Time { get; set; }
        public TimeSpan Span { get; set; }
        public Guid Ref { get; set; }
        public Level Level { get; set; }
        public byte B { get; set; }
        public sbyte Sb { get; set; }
        public short S { get; set; }
        public ushort Us { get; set; }
        public uint Ui { get; set; }
        public long L { get; set; }
        public ulong Ul { get; set; }
        public int? Maybe { get; set; }
        public byte[] Blob { get; set; } = [];
    }

    private sealed class Db(DbContextOptions<Db> o) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b) => b.Entity<Everything>().Property(e => e.Converted).HasConversion<double>();
    }

    private static readonly IEntityType Type = new Db(new DbContextOptionsBuilder<Db>().UseSqlite("DataSource=:memory:").Options).Model.FindEntityType(typeof(Everything))!;

    public static TheoryData<string, object> Values => new()
    {
        { "Text", "Ünïcødé, with \"quotes\"" }, { "Flag", true }, { "Flag", false }, { "Letter", 'ž' },
        { "Amount", 1234.5600m }, { "Converted", 19.99m }, { "Ratio", 0.1 + 0.2 }, { "Small", 3.25f },
        { "At", new DateTime(2027, 3, 1, 12, 30, 45, 123, DateTimeKind.Utc).AddTicks(4567) },
        { "AtOffset", new DateTimeOffset(2027, 3, 1, 12, 30, 45, TimeSpan.FromHours(-5)).AddTicks(1) },
        { "Day", new DateOnly(2027, 2, 28) }, { "Time", new TimeOnly(23, 59, 58, 999) }, { "Span", new TimeSpan(3, 4, 5, 6, 7) },
        { "Ref", Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff") }, { "Level", Level.High },
        { "B", (byte)255 }, { "Sb", (sbyte)-128 }, { "S", (short)-32768 }, { "Us", (ushort)65535 }, { "Ui", uint.MaxValue },
        { "L", long.MinValue }, { "Ul", ulong.MaxValue }, { "Maybe", 42 },
    };

    [Theory, MemberData(nameof(Values))]
    public void Every_value_a_diff_shows_comes_back_as_itself(string property, object value)
    {
        var p = Type.FindProperty(property)!;
        var text = DiffCapture.Text(p, value);
        Assert.NotNull(text);
        Assert.Equal(value, RevertActions<Db>.Parse(text, p));
    }

    [Fact]
    public void An_empty_value_stays_empty_and_a_value_not_shown_is_refused()
    {
        Assert.Null(RevertActions<Db>.Parse(null, Type.FindProperty("Maybe")!));
        Assert.Equal("Everything.Blob cannot be taken back automatically (ADR 0009 §3).",
            Assert.Throws<VetoableException>(() => RevertActions<Db>.Parse("AQI=", Type.FindProperty("Blob")!)).Message);
    }
}
