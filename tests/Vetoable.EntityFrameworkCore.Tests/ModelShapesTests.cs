using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.Shapes
{
    public sealed class Street { public string Name { get; set; } = ""; public Corner Corner { get; set; } = new(); }
    public sealed class Corner { public string Name { get; set; } = ""; }
    public sealed class Phone { public string Number { get; set; } = ""; }

    public sealed class Home
    {
        public int Id { get; set; }
        public Phone Main { get; set; } = new();
        public Phone Spare { get; set; } = new();
        public Phone Json { get; set; } = new();
        public List<Phone> Others { get; set; } = [];
        public Street Street { get; set; } = new();
        public Phone Plain { get; set; } = new();
        public List<Phone> Complexes { get; set; } = [];
        public Phone JsonComplex { get; set; } = new();
    }

    public sealed class Line { public int OrderId { get; set; } public int Number { get; set; } }

    public sealed class Ok { public int Id { get; set; } public Phone Main { get; set; } = new(); public Street? Away { get; set; } }

    public sealed class ShapesDb(DbContextOptions<ShapesDb> o, bool bad) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            if (bad)
            {
                b.Entity<Home>(e =>
                {
                    e.OwnsOne(h => h.Main);                        // fine: in the owner's table
                    e.OwnsOne(h => h.Spare).ToTable("Spares");    // its own table
                    e.OwnsOne(h => h.Json).ToJson();              // owned JSON
                    e.OwnsMany(h => h.Others);                    // OwnsMany
                    e.ComplexProperty(h => h.Street);             // nested complex type
                    e.ComplexProperty(h => h.Plain);              // fine
                    e.ComplexCollection(h => h.Complexes, c => c.ToJson()); // complex collection
                    e.ComplexProperty(h => h.JsonComplex, c => c.ToJson()); // JSON column
                });
                b.Entity<Line>().HasKey(l => new { l.OrderId, l.Number });
                b.Entity<Line>().Property(l => l.Number).ValueGeneratedOnAdd(); // generated and non-generated key parts
            }
            else
            {
                b.Entity<Ok>().OwnsOne(o => o.Main);
                b.Entity<Ok>().ComplexProperty(o => o.Away, c => c.Ignore(s => s.Corner));
            }
            b.AddVetoable();
        }
    }
}

namespace Vetoable.EntityFrameworkCore.Tests
{
    using Shapes;

    /// <summary>
    /// ADR 0003, matrix B6, B8, B21, C5: shapes a change could not show are refused at startup, all of them in one message;
    /// owned and complex values in the owner's own row are fine.
    /// </summary>
    public class ModelShapesTests
    {
        private static Microsoft.EntityFrameworkCore.Metadata.IModel Model(bool bad) =>
            new ShapesDb(new DbContextOptionsBuilder<ShapesDb>().UseSqlite("DataSource=:memory:")
                .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, PerShape>().Options, bad).Model;

        private sealed class PerShape : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
        {
            public object Create(DbContext context, bool designTime) => new object();
        }

        [Fact]
        public void Shapes_a_change_could_not_show_do_not_stop_the_app_and_are_named_at_once()
        {
            // ADR 0027 §5: only a key with generated and non-generated parts still stops startup; the rest is refused when written.
            var message = Assert.Throws<InvalidOperationException>(() => ModelValidation.ThrowIfUnsupported(Model(bad: true))).Message;
            Assert.Equal("Vetoable cannot show changes to these properties or shapes (map values to simple types with a ValueConverter; the shapes "
                         + "come in v0.2): Line (key with generated and non-generated parts; v0.2)", message);
            var unshowable = ModelValidation.Unshowable(Model(bad: true));
            Assert.Contains("Home.Json (owned JSON)", unshowable);
            Assert.Contains("Home.Others (OwnsMany)", unshowable);
            Assert.Contains(unshowable, l => l.Contains("Home.Complexes (complex collection)"));
            Assert.Contains(unshowable, l => l.Contains("Home.Street (nested complex type)"));
            Assert.Contains(unshowable, l => l.Contains("Home.JsonComplex (JSON column)"));
            Assert.DoesNotContain(unshowable, l => l.Contains("Home.Main") || l.Contains("Home.Spare") || l.Contains("Home.Plain"));
            Assert.Empty(ModelValidation.NotShown(Model(bad: true)));
        }

        [Fact]
        public void Owned_and_complex_values_in_the_owners_row_are_fine()
        {
            ModelValidation.ThrowIfUnsupported(Model(bad: false));
        }
    }
}
