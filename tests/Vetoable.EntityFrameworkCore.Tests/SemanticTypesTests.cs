using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.Kinds
{
    public enum Size { Small, Large }

    public sealed class Box
    {
        public int Id { get; set; }
        public string Label { get; set; } = "";
        public char Code { get; set; }
        public long Big { get; set; }
        public short Small { get; set; }
        public byte Tiny { get; set; }
        public decimal Price { get; set; }
        public double Ratio { get; set; }
        public float Weight { get; set; }
        public bool Open { get; set; }
        public DateTime Made { get; set; }
        public DateTimeOffset Sent { get; set; }
        public DateOnly Day { get; set; }
        public Guid Ref { get; set; }
        public Size Size { get; set; }
        public Size? MaybeSize { get; set; }
        public TimeSpan Wait { get; set; }
        public int? Count { get; set; }
        public int ShelfId { get; set; }
    }

    public sealed class Shelf
    {
        public int Id { get; set; }
    }

    public sealed class BoxActions
    {
        [AgentAction("box.pack")]
        public Task Pack(int boxId, decimal? price, string label, string? note, Size size, Guid batch, bool urgent = false, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    public sealed class BoxDb(DbContextOptions<BoxDb> o) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<Box>().HasOne<Shelf>().WithMany().HasForeignKey(x => x.ShelfId); // a foreign key without a navigation
            b.AddVetoable();
        }
    }
}

namespace Vetoable.EntityFrameworkCore.Tests
{
    using Kinds;

    /// <summary>
    /// What agents are told a field or an argument is (ADR 0003): one of a few JSON-like kinds, enums with their names, and
    /// whether an argument must be given. A foreign key without a navigation is a relationship too (X14).
    /// </summary>
    public class SemanticTypesTests
    {
        private static SemanticModel Model()
        {
            using var db = new BoxDb(new DbContextOptionsBuilder<BoxDb>().UseSqlite("DataSource=:memory:").Options);
            return SemanticModelBuilder.Build(db.Model, new ActionRegistry([typeof(BoxActions)]), null, []);
        }

        [Fact]
        public void Each_field_has_its_kind()
        {
            var box = Model().Entity("Box")!;
            var kinds = box.Fields.ToDictionary(f => f.Name, f => f.Type);
            Assert.Equal(new Dictionary<string, SemanticType>
            {
                ["Id"] = SemanticType.Integer, ["Label"] = SemanticType.String, ["Code"] = SemanticType.String, ["Big"] = SemanticType.Integer,
                ["Small"] = SemanticType.Integer, ["Tiny"] = SemanticType.Integer, ["Price"] = SemanticType.Decimal, ["Ratio"] = SemanticType.Decimal,
                ["Weight"] = SemanticType.Decimal, ["Open"] = SemanticType.Boolean, ["Made"] = SemanticType.DateTime, ["Sent"] = SemanticType.DateTime,
                ["Day"] = SemanticType.DateTime, ["Ref"] = SemanticType.Guid, ["Size"] = SemanticType.Enum, ["MaybeSize"] = SemanticType.Enum,
                ["Wait"] = SemanticType.Other, ["Count"] = SemanticType.Integer, ["ShelfId"] = SemanticType.Integer,
            }, kinds);
            Assert.Equal(["Small", "Large"], box.Fields.Single(f => f.Name == "MaybeSize").EnumValues!);
            Assert.Null(box.Fields.Single(f => f.Name == "Price").EnumValues);
            Assert.True(box.Fields.Single(f => f.Name == "Id").IsKey);
            Assert.Equal([("ShelfId", "Shelf", RelationshipKind.One, "ShelfId")],
                box.Relationships.Select(r => (r.Name, r.Target, r.Kind, string.Join(",", r.ForeignKey))));
        }

        [Fact]
        public void Each_argument_has_its_kind_and_says_whether_it_must_be_given()
        {
            var pack = Model().Action("box.pack")!;
            Assert.Equal(
                [("boxId", SemanticType.Integer, true), ("price", SemanticType.Decimal, false), ("label", SemanticType.String, true), ("note", SemanticType.String, false),
                 ("size", SemanticType.Enum, true), ("batch", SemanticType.Guid, true), ("urgent", SemanticType.Boolean, false)],
                pack.Parameters.Select(p => (p.Name, p.Type, p.Required)));
        }
    }
}
