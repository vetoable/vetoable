using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.Names
{
    public sealed class Both { public int Id { get; set; } public string Title { get; set; } = ""; public string Name { get; set; } = ""; public string DisplayName { get; set; } = ""; }
    public sealed class TitleOnly { public int Id { get; set; } public string Title { get; set; } = ""; public int Name { get; set; } }
    public sealed class Nameless { public int Id { get; set; } public string Code { get; set; } = ""; }

    public sealed class NamesDb(DbContextOptions<NamesDb> o) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<Both>();
            b.Entity<TitleOnly>();
            b.Entity<Nameless>().Property<string>("Name");
        }
    }
}

namespace Vetoable.EntityFrameworkCore.Tests
{
    using Names;

    /// <summary>
    /// ADR 0019 §7: the field that names a record for people - vetoable.json's displayField, else DisplayName, Name or Title, the
    /// first that is a string property of the class - and the name a change keeps: as people knew it before, or as it was made.
    /// </summary>
    public class DisplayNameTests
    {
        private static Microsoft.EntityFrameworkCore.Metadata.IEntityType T<TEntity>() =>
            new NamesDb(new DbContextOptionsBuilder<NamesDb>().UseSqlite("DataSource=:memory:").Options).Model.FindEntityType(typeof(TEntity))!;

        [Fact]
        public void The_name_field_is_said_or_found_by_convention()
        {
            Assert.Equal("DisplayName", DisplayFields.Resolve(T<Both>(), null)!.Name);
            Assert.Equal("Title", DisplayFields.Resolve(T<TitleOnly>(), null)!.Name); // its Name is a number
            Assert.Null(DisplayFields.Resolve(T<Nameless>(), null));                    // its Name is a shadow property
            Assert.Equal("Name", new DisplayFields(VetoableJson.Parse("""{ "entities": { "Both": { "displayField": "Name" } } }""")).Of(T<Both>())!.Name);
            foreach (var bad in new[] { "Nope", "Id", "Name" })
                Assert.Throws<InvalidOperationException>(() => DisplayFields.Resolve(T<Nameless>(), VetoableJson.Parse($$"""{ "entities": { "Nameless": { "displayField": "{{bad}}" } } }""")));
        }

        [Fact]
        public async Task A_change_names_its_rows_as_people_knew_them()
        {
            await using var shop = new Shop(configureVetoable: v => v.UseJson("""{ "entities": { "Order": { "displayField": "Customer" }, "Refund": { "displayField": "Reason" } } }"""));
            var edit = await shop.Vetoable.ProposeAsync(shop.Actions.Call(BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Customer = "Eve" } }),
                Principal.Human("jordan"), InitiatorKind.Human);
            Assert.Equal("Sam", edit.Diff.Changes.Single().DisplayName); // before the change
            var refund = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "late" }),
                Principal.Human("jordan"), InitiatorKind.Human);
            Assert.Equal([("Order", "Bob"), ("Refund", "late")], refund.Diff.Changes.Select(c => (c.Entity, c.DisplayName)).Order());
            var empty = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "" }),
                Principal.Human("jordan"), InitiatorKind.Human);
            Assert.Null(empty.Diff.Changes.Single(c => c.Entity == "Refund").DisplayName);
        }
    }
}
