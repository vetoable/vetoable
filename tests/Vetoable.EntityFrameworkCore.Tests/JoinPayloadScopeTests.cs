using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

public sealed class JOrder { public int Id { get; set; } public string Region { get; set; } = ""; public List<JTag> Tags { get; set; } = []; }
public sealed class JTag { public int Id { get; set; } public List<JOrder> Orders { get; set; } = []; }

/// <summary>A join table with a key of its own and a payload, so its foreign keys are in neither its key nor the fields a change to the payload carries.</summary>
public sealed class JoinDb(DbContextOptions<JoinDb> options) : DbContext(options)
{
    public DbSet<JOrder> Orders => Set<JOrder>();
    public DbSet<JTag> Tags => Set<JTag>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<JOrder>().Property(o => o.Id).ValueGeneratedNever();
        b.Entity<JTag>().Property(o => o.Id).ValueGeneratedNever();
        b.Entity<JOrder>().HasMany(o => o.Tags).WithMany(t => t.Orders).UsingEntity<Dictionary<string, object>>("OrderTag",
            r => r.HasOne<JTag>().WithMany().HasForeignKey("TagId"),
            l => l.HasOne<JOrder>().WithMany().HasForeignKey("OrderId"),
            j => { j.IndexerProperty<int>("Id"); j.IndexerProperty<string>("Note"); j.HasKey("Id"); j.Property<int>("Id").ValueGeneratedNever(); });
        // An entity without a class of its own and without a foreign key: it has no ends to be judged by.
        b.SharedTypeEntity<Dictionary<string, object>>("Bag", j => { j.IndexerProperty<int>("Id").ValueGeneratedNever(); j.IndexerProperty<string>("Note"); j.HasKey("Id"); });
        b.AddVetoable();
    }
}

public sealed class BagActions(JoinDb db)
{
    [AgentAction("bags.note", Description = "Write a bag's note")]
    public async Task Note(int id, string note, CancellationToken ct)
    {
        (await db.Set<Dictionary<string, object>>("Bag").FindAsync([id], ct))!["Note"] = note;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("tags.note", Description = "Write the note of a tag on an order")]
    public async Task TagNote(int id, string note, CancellationToken ct)
    {
        (await db.Set<Dictionary<string, object>>("OrderTag").AsTracking().SingleAsync(t => EF.Property<int>(t, "Id") == id, ct))["Note"] = note; // tracked, whatever the context's default
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>ADR 0006: a changed join row whose ends are not in its key nor among its changed fields is judged by the ends in its stored row.</summary>
public class JoinPayloadScopeTests
{
    private static async Task<(ServiceProvider Sp, SqliteConnection Db)> Start(Action<VetoableBuilder>? more = null, bool noTracking = false)
    {
        var db = new SqliteConnection("DataSource=:memory:");
        db.Open();
        var services = new ServiceCollection();
        services.AddDbContext<JoinDb>(o => { o.UseSqlite(db); if (noTracking) o.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking); });
        services.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        services.AddScoped<BagActions>();
        services.AddVetoable<JoinDb>(v => { v.AddActions<BagActions>().AddRowScope<JOrder>(p => p.Id == "priya" ? o => o.Region == "ON" : o => true); more?.Invoke(v); });
        var sp = services.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<JoinDb>();
            ctx.Database.EnsureCreated();
            ctx.Orders.AddRange(new JOrder { Id = 1, Region = "ON" }, new JOrder { Id = 2, Region = "QC" });
            ctx.Tags.Add(new JTag { Id = 1 });
            ctx.SaveChanges();
            var join = ctx.Set<Dictionary<string, object>>("OrderTag");
            join.Add(new Dictionary<string, object> { ["Id"] = 10, ["OrderId"] = 1, ["TagId"] = 1, ["Note"] = "a" });
            join.Add(new Dictionary<string, object> { ["Id"] = 20, ["OrderId"] = 2, ["TagId"] = 1, ["Note"] = "b" });
            ctx.Set<Dictionary<string, object>>("Bag").Add(new Dictionary<string, object> { ["Id"] = 5, ["Note"] = "a" });
            ctx.SaveChanges();
        }
        return (sp, db);
    }

    private static EntityChange NoteChange(string key) => new("OrderTag", key, ChangeKind.Modified, [new FieldChange("Note", "x", "y")]);

    [Fact]
    public async Task A_modified_join_row_with_a_payload_is_judged_by_the_ends_of_its_stored_row_not_hidden_from_everyone()
    {
        var (sp, db) = await Start();
        await using var _ = sp; using var __ = db;
        var rows = sp.GetRequiredService<IRowScopeCheck>();
        var priya = Principal.Human("priya"); // her scope is ON
        Assert.True(await rows.CanSeeChangeAsync(priya, NoteChange("10"), default)); // the order is hers: before, hidden from everyone but the author
        Assert.False(await rows.CanSeeChangeAsync(priya, NoteChange("20"), default)); // another tenant's order: still hidden
        Assert.True(await rows.CanSeeChangeAsync(Principal.Human("marcus"), NoteChange("20"), default)); // no scope for him
        Assert.True(await rows.CanSeeRowAsync(priya, new RecordRef("OrderTag", "10"), default)); // the record path reads the stored row too
        Assert.False(await rows.CanSeeRowAsync(priya, new RecordRef("OrderTag", "20"), default));
        // Fails closed: no such row, or a key that is none.
        Assert.False(await rows.CanSeeChangeAsync(priya, NoteChange("999"), default));
        Assert.False(await rows.CanSeeChangeAsync(priya, NoteChange("not-a-number"), default));
    }

    private static Task<ChangeSet> Propose(ServiceProvider sp, string who, string action, object args) =>
        sp.GetRequiredService<ChangeSetService>().ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call(action, args), Principal.Human(who), InitiatorKind.Human);

    private static readonly Principal Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus");

    [Fact]
    public async Task A_table_with_no_ends_and_no_scope_is_hidden_and_refused_with_what_to_declare_once_the_app_scopes_rows()
    {
        var (sp, db) = await Start();
        await using var _ = sp; using var __ = db;
        var rows = sp.GetRequiredService<IRowScopeCheck>();
        foreach (var who in new[] { Priya, Marcus })
        {
            Assert.False(await rows.CanSeeRowAsync(who, new RecordRef("Bag", "5"), default)); // nothing to judge it by: hidden
            var refused = await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(sp, who.Id, "bags.note", new { id = 5, note = "x" })); // before: written, though nobody could read it
            Assert.Contains("AllRows(\"Bag\")", refused.Message); // says what to declare, not "Bag 5 was not found"
        }
        Assert.Equal(ChangeSetStatus.Pending, (await Propose(sp, "priya", "tags.note", new { id = 10, note = "x" })).Status); // the control: a join row of her order
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(sp, "priya", "tags.note", new { id = 20, note = "x" })); // another tenant's order
    }

    [Fact]
    public async Task In_an_app_that_declares_no_row_scope_such_a_table_is_read_and_written_like_any_other()
    {
        var db = new SqliteConnection("DataSource=:memory:");
        db.Open();
        var services = new ServiceCollection();
        services.AddDbContext<JoinDb>(o => o.UseSqlite(db));
        services.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        services.AddScoped<BagActions>();
        services.AddVetoable<JoinDb>(v => v.AddActions<BagActions>());
        await using var sp = services.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<JoinDb>();
            ctx.Database.EnsureCreated();
            ctx.Set<Dictionary<string, object>>("Bag").Add(new Dictionary<string, object> { ["Id"] = 5, ["Note"] = "a" });
            ctx.SaveChanges();
        }
        var cs = await Propose(sp, "priya", "bags.note", new { id = 5, note = "x" });
        var service = sp.GetRequiredService<ChangeSetService>();
        Assert.True(await service.SeesEveryRowAsync(Marcus, cs)); // before: hidden from everyone, so a suggestion nobody could approve
        Assert.Equal(ChangeSetStatus.Applied, (await service.ApproveAsync(cs.Id, Marcus)).Status);
        db.Dispose();
    }

    [Fact]
    public async Task A_scope_declared_by_name_is_the_rule_for_a_table_with_no_ends_and_changes_nothing_for_join_tables()
    {
        // Declared for Bag alone, by its name: rows with the note "locked" are nobody's but Marcus's.
        var (sp, db) = await Start(v => v.AddRowScope("Bag", p => p.Id == "marcus" ? d => true : d => (string)d["Note"] != "locked"));
        await using var _ = sp; using var __ = db;
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<JoinDb>();
            ctx.Set<Dictionary<string, object>>("Bag").Add(new Dictionary<string, object> { ["Id"] = 6, ["Note"] = "locked" });
            ctx.SaveChanges();
        }
        var rows = sp.GetRequiredService<IRowScopeCheck>();
        Assert.True(await rows.CanSeeRowAsync(Priya, new RecordRef("Bag", "5"), default));
        Assert.False(await rows.CanSeeRowAsync(Priya, new RecordRef("Bag", "6"), default));
        Assert.True(await rows.CanSeeRowAsync(Marcus, new RecordRef("Bag", "6"), default));
        Assert.Equal(ChangeSetStatus.Pending, (await Propose(sp, "priya", "bags.note", new { id = 5, note = "x" })).Status);
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(sp, "priya", "bags.note", new { id = 6, note = "x" })); // outside the declared scope
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(sp, "priya", "bags.note", new { id = 5, note = "locked" })); // would end up outside it
        Assert.Equal(ChangeSetStatus.Pending, (await Propose(sp, "marcus", "bags.note", new { id = 6, note = "open" })).Status);
        // The join table is untouched by Bag's declaration: still both ends.
        Assert.False(await rows.CanSeeRowAsync(Priya, new RecordRef("OrderTag", "20"), default));
        Assert.True(await rows.CanSeeRowAsync(Priya, new RecordRef("OrderTag", "10"), default));
    }

    /// <summary>The review's scenario: a declaration that reaches a join table must never stand in for "both ends".</summary>
    [Theory]
    [InlineData(true)]  // AllRows("OrderTag")
    [InlineData(false)] // a scope of its own on the join table
    public async Task A_scope_declared_for_a_join_table_is_asked_as_well_as_its_ends_never_instead(bool allRows)
    {
        var (sp, db) = await Start(v =>
        {
            if (allRows) v.AllRows("OrderTag"); else v.AddRowScope("OrderTag", p => d => (string)d["Note"] != "locked");
            v.AllRows("Bag");
        });
        await using var _ = sp; using var __ = db;
        var (rows, service) = (sp.GetRequiredService<IRowScopeCheck>(), sp.GetRequiredService<ChangeSetService>());
        Assert.False(await rows.CanSeeRowAsync(Priya, new RecordRef("OrderTag", "20"), default)); // row 20 points at tenant QC's order 2
        Assert.False(await rows.CanSeeChangeAsync(Priya, NoteChange("20"), default));
        Assert.False(await rows.CanSeeChangeAsync(Priya, new EntityChange("OrderTag", "30", ChangeKind.Added,
            [new FieldChange("OrderId", null, "2"), new FieldChange("TagId", null, "1"), new FieldChange("Note", null, "n")]) { PlaceholderKey = false }, default)); // "tag added to QC's order 2"
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(sp, "priya", "tags.note", new { id = 20, note = "x" })); // nor may she propose it
        var theirs = await Propose(sp, "marcus", "tags.note", new { id = 20, note = "x" });
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ApproveAsync(theirs.Id, Priya)); // nor approve it
        Assert.True(await rows.CanSeeRowAsync(Priya, new RecordRef("OrderTag", "10"), default)); // the control: her own order's tag
        Assert.True(await rows.CanSeeChangeAsync(Priya, new EntityChange("OrderTag", "31", ChangeKind.Added,
            [new FieldChange("OrderId", null, "1"), new FieldChange("TagId", null, "1"), new FieldChange("Note", null, "n")]) { PlaceholderKey = false }, default)); // judged in memory, the bag filled
        Assert.True(await rows.CanSeeRowAsync(Priya, new RecordRef("Bag", "5"), default)); // AllRows by name: every row, said
        if (allRows) return;
        // Its own scope counts too: a row of her own order that the declared scope leaves out is not hers either.
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(sp, "priya", "tags.note", new { id = 10, note = "locked" })); // would end up outside it
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<JoinDb>();
            (await ctx.Set<Dictionary<string, object>>("OrderTag").FindAsync(10))!["Note"] = "locked";
            ctx.SaveChanges();
        }
        Assert.False(await rows.CanSeeRowAsync(Priya, new RecordRef("OrderTag", "10"), default));
        Assert.False(await rows.CanSeeChangeAsync(Priya, new EntityChange("OrderTag", "32", ChangeKind.Added,
            [new FieldChange("OrderId", null, "1"), new FieldChange("TagId", null, "1"), new FieldChange("Note", null, "locked")]) { PlaceholderKey = false }, default));
    }

    [Fact]
    public async Task A_scope_on_the_type_every_class_less_table_shares_is_refused_at_startup_and_so_is_a_name_the_model_does_not_have()
    {
        foreach (var (declare, says) in new (Action<VetoableBuilder>, string)[]
                 {
                     (v => v.AllRows<Dictionary<string, object>>(), "by name"),
                     (v => v.AddRowScope<Dictionary<string, object>>(p => d => true), "by name"),
                     (v => v.AllRows("NoSuchTable"), "NoSuchTable"),
                 })
        {
            var refused = await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                var (sp, db) = await Start(declare);
                await using var _ = sp; using var __ = db;
                sp.GetRequiredService<SemanticModel>();
            });
            Assert.Contains(says, refused.ToString());
        }
    }

    [Fact]
    public async Task A_join_row_is_judged_after_saving_on_a_context_that_does_not_track_its_queries()
    {
        var (sp, db) = await Start(noTracking: true);
        await using var _ = sp; using var __ = db;
        Assert.Equal(ChangeSetStatus.Pending, (await Propose(sp, "priya", "tags.note", new { id = 10, note = "x" })).Status); // before: "Unexpected error" - the row read back was not tracked
        var refused = await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(sp, "priya", "tags.note", new { id = 20, note = "x" }));
        Assert.DoesNotContain("nexpected", refused.Message);
    }

    [Fact]
    public async Task What_cannot_be_taken_back_says_a_link_only_for_a_table_that_links()
    {
        var (sp, db) = await Start(v => v.AllRows("Bag"));
        await using var _ = sp; using var __ = db;
        var service = sp.GetRequiredService<ChangeSetService>();
        var link = await service.ApproveAsync((await Propose(sp, "marcus", "tags.note", new { id = 10, note = "x" })).Id, Priya);
        var bag = await service.ApproveAsync((await Propose(sp, "marcus", "bags.note", new { id = 5, note = "x" })).Id, Priya);
        Assert.Equal((TakeBackCodes.LinkTable, TakeBackCodes.ByHand), (service.CannotTakeBack(link), service.CannotTakeBack(bag))); // a property bag links nothing
        Assert.DoesNotContain("link", TakeBackCodes.Text(TakeBackCodes.ByHand, []));
    }
}
