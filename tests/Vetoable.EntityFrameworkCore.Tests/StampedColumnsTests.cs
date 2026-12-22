using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0028: what may be declared stamped, what a stamped value must be, what <c>init</c> suggests, and ActingAs.</summary>
public class StampedColumnsTests
{
    private static Shop With(string fields) => new(configureVetoable: v => v.Json = VetoableJson.Parse($$"""{ "entities": { {{fields}} } }"""));

    private static string Start(string entity, string field, string stamped)
    {
        var shop = With($"\"{entity}\": {{ \"fields\": {{ \"{field}\": {{ \"stamped\": \"{stamped}\" }} }} }}");
        try { return Assert.Throws<InvalidOperationException>(() => shop.Services.GetRequiredService<StampedColumns>()).Message; }
        finally { shop.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [Fact]
    public void A_key_a_foreign_key_money_and_a_direct_edit_are_never_stamped()
    {
        Assert.Contains("Order.Id is stamped token but it is a key", Start("Order", "Id", "token"));
        Assert.Contains("Refund.OrderId is stamped token but it is a foreign key", Start("Refund", "OrderId", "token"));
        Assert.Contains("Order.Paid is stamped time but it is money", Start("Order", "Paid", "time")); // [Money]
        Assert.Contains("Order.Status is stamped person but it is a direct edit", Start("Order", "Status", "person")); // [DirectEdit]
    }

    [Fact]
    public void The_kind_must_fit_the_type_and_be_one_of_the_three()
    {
        Assert.Contains("Refund.Reason is stamped time but it holds String, not a date or time", Start("Refund", "Reason", "time"));
        Assert.Contains("Shipment.CreatedAt is stamped person but it holds DateTimeOffset", Start("Shipment", "CreatedAt", "person"));
        Assert.Contains("stamped 'weekly' is not known", Start("Shipment", "CreatedAt", "weekly"));
        Assert.Contains("Shipment.Nope is stamped but is not a field of Shipment", Start("Shipment", "Nope", "time"));
        Assert.Contains("the attribute says stamped Time, vetoable.json says 'person'", Start("Ledger", "CreatedAt", "person"));
    }

    [Fact]
    public async Task The_attribute_declares_and_the_values_are_checked_by_kind()
    {
        await using var shop = new Shop();
        var stamped = shop.Services.GetRequiredService<StampedColumns>();
        Assert.Equal(StampKind.Token, stamped.Of("Ledger")!["Version"]);
        var run = new StampedColumns.Context(DateTimeOffset.UtcNow, [], new HashSet<string> { "jordan" });
        string? Check(StampKind k, string? before, string? after) => stamped.Verify("Ledger", "1", "F", k, before, after, run);
        Assert.Null(Check(StampKind.Time, null, DateTimeOffset.UtcNow.AddMinutes(3).ToString("O")));
        Assert.NotNull(Check(StampKind.Time, null, DateTimeOffset.UtcNow.AddHours(3).ToString("O")));
        Assert.Null(Check(StampKind.Time, "2020-01-01T00:00:00.0000000+00:00", "2020-01-01T00:00:00.0000000+00:00")); // not written
        Assert.Null(Check(StampKind.Time, "x", null)); // cleared
        Assert.Null(Check(StampKind.Person, null, "jordan"));
        Assert.NotNull(Check(StampKind.Person, null, "mallory"));
        Assert.Null(Check(StampKind.Token, null, Guid.NewGuid().ToString()));
        Assert.NotNull(Check(StampKind.Token, null, "drop table"));
        var recorded = new StampedColumns.Context(DateTimeOffset.UtcNow, [DateTimeOffset.UtcNow.AddDays(-3)], new HashSet<string>());
        Assert.Null(stamped.Verify("Ledger", "1", "F", StampKind.Time, null, DateTimeOffset.UtcNow.AddDays(-3).ToString("O"), recorded)); // the tape's time, replayed days later
    }

    [Fact]
    public async Task Init_suggests_the_conventional_names_and_concurrency_tokens()
    {
        await using var shop = new Shop();
        var ledger = shop.Query(db => VetoableInit.Suggest(db.Model, null)).Entities["Ledger"].Fields;
        Assert.Equal("time", ledger["CreatedAt"].Stamped);
        Assert.Equal("time", ledger["LastModified"].Stamped);
        Assert.Equal("person", ledger["LastModifiedBy"].Stamped);
        Assert.Equal("token", ledger["Version"].Stamped); // a concurrency token the app sets
        Assert.Contains("concurrency token", ledger["Version"].Source);
        Assert.DoesNotContain("Title", ledger.Keys);
    }

    [Fact]
    public async Task An_entry_an_earlier_init_wrote_gets_the_stamped_suggestion_and_a_persons_entry_does_not()
    {
        await using var shop = new Shop();
        var earlier = new VetoableJson.JsonField { ReadOnly = true, Source = "suggested by init: the name 'CreatedAt' looks set by the app; check it" };
        var mine = new VetoableJson.JsonField { Description = "when we got it", Source = "Sam: not a stamp" };
        var existing = new VetoableJson { Entities = { ["Ledger"] = new VetoableJson.JsonEntity { Fields = { ["CreatedAt"] = earlier, ["LastModified"] = mine } } } };
        var fields = shop.Query(db => VetoableInit.Suggest(db.Model, existing)).Entities["Ledger"].Fields;
        Assert.Equal(("time", true), (fields["CreatedAt"].Stamped, fields["CreatedAt"].ReadOnly == true));
        Assert.Null(fields["LastModified"].Stamped);
        Assert.Equal("when we got it", fields["LastModified"].Description);
    }

    [Theory]
    [InlineData("ConcurrencyStamp", "token")]
    [InlineData("CreationTime", "time")]
    [InlineData("CreatorId", "person")]
    [InlineData("LastModificationTime", "time")]
    [InlineData("LastModifierId", "person")]
    public void Init_knows_the_audit_columns_of_ABP_and_Identity(string field, string kind)
    {
        using var db = new AbpShapedDb(new DbContextOptionsBuilder<AbpShapedDb>().UseSqlite("DataSource=:memory:").Options);
        Assert.Equal(kind, VetoableInit.Suggest(db.Model, null).Entities["AbpProduct"].Fields[field].Stamped);
    }

    [Fact]
    public void Init_does_not_suggest_a_deletion_column_unless_the_entity_has_a_separate_deleted_flag()
    {
        // ADR 0028 §9: without a flag the timestamp IS the deletion, so it stays an ordinary, visible, approved field.
        using var db = new AbpShapedDb(new DbContextOptionsBuilder<AbpShapedDb>().UseSqlite("DataSource=:memory:").Options);
        var fields = VetoableInit.Suggest(db.Model, null).Entities["AbpProduct"].Fields;
        Assert.DoesNotContain("DeletionTime", fields.Keys);
        Assert.DoesNotContain("DeleterId", fields.Keys);
        Assert.Equal("time", fields["CreationTime"].Stamped); // the others are unaffected
        var flagged = VetoableInit.Suggest(db.Model, null).Entities["AbpFlagged"].Fields; // IsDeleted is there: the flag stays ordinary
        Assert.Equal(("time", "person"), (flagged["DeletionTime"].Stamped, flagged["DeleterId"].Stamped));
        Assert.DoesNotContain("IsDeleted", flagged.Keys);
    }

    [Fact]
    public void When_EF_has_no_member_Vetoable_knows_for_the_filters_startup_stops_with_a_stamped_field_and_not_without()
    {
        using var db = new FilteredDb(new DbContextOptionsBuilder<FilteredDb>().UseSqlite("DataSource=:memory:").Options);
        var declared = StampedColumns.Build(db.Model, VetoableJson.Parse("""{ "entities": { "Gone": { "fields": { "Name": { "stamped": "person" } } } } }"""));
        var ex = Assert.Throws<InvalidOperationException>(() => declared.RefuseFilterColumns(db.Model, _ => null)); // "member not found"
        Assert.Contains("cannot check whether a global query filter reads them", ex.Message);
        Assert.Contains(typeof(DbContext).Assembly.GetName().Version!.ToString(), ex.Message); // names the EF version
        StampedColumns.None.RefuseFilterColumns(db.Model, _ => null); // nothing declared: nothing to check, the app starts
    }

    [Fact]
    public void A_stamped_field_a_global_query_filter_reads_stops_startup()
    {
        using var db = new FilteredDb(new DbContextOptionsBuilder<FilteredDb>().UseSqlite("DataSource=:memory:").Options);
        var stamped = StampedColumns.Build(db.Model, VetoableJson.Parse("""{ "entities": { "Gone": { "fields": { "DeletedAt": { "stamped": "time" } } } } }"""));
        var ex = Assert.Throws<InvalidOperationException>(() => stamped.RefuseFilterColumns(db.Model));
        Assert.Contains("a global query filter reads Gone.DeletedAt", ex.Message);
        var flagged = StampedColumns.Build(db.Model, VetoableJson.Parse("""{ "entities": { "Gone": { "fields": { "Name": { "stamped": "person" } } } } }"""));
        flagged.RefuseFilterColumns(db.Model); // the filter reads DeletedAt, not Name
    }

    [Fact]
    public async Task ActingAs_is_the_author_in_a_run_and_null_outside_one()
    {
        await using var shop = new Shop(configureVetoable: v => v.AddAgentProfile("agent:x", ["ledgers.touch"]));
        shop.Query(db => { db.Add(new Ledger { Id = 1 }); return db.SaveChanges(); });
        using (var scope = shop.Services.CreateScope()) Assert.Null(scope.ServiceProvider.GetRequiredService<VetoableExecutionContext>().ActingAs);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("ledgers.touch", new { id = 1 }), Principal.Human("jordan").Via(Principal.Agent("agent:x")), InitiatorKind.Agent);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"))).Status);
        Assert.Equal("jordan", shop.Query(db => db.Ledgers.Single().LastModifiedBy)); // the person who asked: not the agent, not the approver
    }
}

public sealed class AbpProduct
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreationTime { get; set; }
    public Guid? CreatorId { get; set; }
    public DateTime? LastModificationTime { get; set; }
    public Guid? LastModifierId { get; set; }
    public DateTime? DeletionTime { get; set; }
    public Guid? DeleterId { get; set; }
}

public sealed class AbpShapedDb(DbContextOptions<AbpShapedDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<AbpProduct>().Property(p => p.ConcurrencyStamp).IsConcurrencyToken();
        b.Entity<AbpFlagged>();
        b.AddVetoable();
    }
}

public sealed class AbpFlagged
{
    public Guid Id { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletionTime { get; set; }
    public Guid? DeleterId { get; set; }
}

public sealed class Gone { public int Id { get; set; } public string Name { get; set; } = ""; public DateTimeOffset? DeletedAt { get; set; } }

public sealed class FilteredDb(DbContextOptions<FilteredDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Gone>().HasQueryFilter(g => g.DeletedAt == null); // "deleted" is this being set
        b.AddVetoable();
    }
}
