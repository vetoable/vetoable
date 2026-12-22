using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

public sealed class CatalogItem
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    [Money(Currency = "USD")] public decimal Price { get; set; }
    public int AvailableStock { get; set; }
    public int RestockThreshold { get; set; }
}

public sealed class CatalogDb(DbContextOptions<CatalogDb> o) : DbContext(o)
{
    public DbSet<CatalogItem> Items => Set<CatalogItem>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<CatalogItem>().Property(i => i.Id).ValueGeneratedNever();
}

/// <summary>eShop's catalog: the app's own ways to change stock and price.</summary>
public sealed class CatalogActions(CatalogDb db)
{
    [AgentAction("stock.add")]
    public async Task AddStock([RefersTo<CatalogItem>] int id, int quantity) { (await db.Items.FindAsync(id))!.AvailableStock += quantity; await db.SaveChangesAsync(); }

    [AgentAction("price.change")]
    public async Task ChangePrice([RefersTo<CatalogItem>] int id, decimal price) { (await db.Items.FindAsync(id))!.Price = price; await db.SaveChangesAsync(); }
}

/// <summary>ADR 0019 §4: vetoable.update_fields edits only fields marked directEdit, and exists only when one is.</summary>
public class DirectEditTests
{
    private sealed class Lines : ILoggerProvider, ILogger
    {
        public readonly List<string> All = new();
        public ILogger CreateLogger(string category) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f) { lock (All) All.Add($"{level}: {f(state, ex)}"); }
    }

    private static (ServiceProvider Sp, SqliteConnection Db) Start(string? json, Lines? log = null)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var s = new ServiceCollection();
        s.AddDbContext<CatalogDb>(o => o.UseSqlite(connection));
        s.AddScoped<CatalogActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        if (log is not null) s.AddLogging(b => b.AddProvider(log));
        s.AddVetoable<CatalogDb>(v => { v.AddActions<CatalogActions>(); if (json is not null) v.UseJson(json); });
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDb>();
        db.Database.EnsureCreated();
        db.Items.Add(new CatalogItem { Id = 99, Name = "Adventurer GPS Watch", Price = 109.99m, AvailableStock = 100, RestockThreshold = 10 });
        db.SaveChanges();
        return (sp, connection);
    }

    private const string Marked = """{ "entities": { "CatalogItem": { "fields": { "Price": { "directEdit": true }, "RestockThreshold": { "directEdit": true } } } } }""";

    private static ActionCall Edit(IServiceProvider sp, object fields) =>
        sp.GetRequiredService<ActionRegistry>().Call(UpdateFieldsAction.Name, new { entity = "CatalogItem", key = "99", fields });

    [Fact]
    public async Task Without_a_marked_field_the_field_edit_does_not_exist()
    {
        var (sp, db) = Start(null);
        await using var _ = sp; await using var __ = db;
        Assert.Null(sp.GetRequiredService<IActionCatalog>().Find(UpdateFieldsAction.Name));
        Assert.Null(sp.GetRequiredService<SemanticModel>().Action(UpdateFieldsAction.Name));
        Assert.DoesNotContain(sp.GetRequiredService<ActionRegistry>().Actions, a => a.Name == UpdateFieldsAction.Name);
        var ex = await Assert.ThrowsAsync<VetoableException>(() => sp.GetRequiredService<ChangeSetService>().ProposeAsync(
            new ActionCall(UpdateFieldsAction.Name, "any", """{"entity":"CatalogItem","key":"99","fields":{"Price":1}}"""), Principal.Human("priya"), InitiatorKind.Human));
        Assert.Contains("Unknown action", ex.Message);
    }

    [Fact]
    public async Task Only_marked_fields_are_edited_for_people_too()
    {
        var (sp, db) = Start(Marked);
        await using var _ = sp; await using var __ = db;
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var ok = await vetoable.ProposeAsync(Edit(sp, new { RestockThreshold = 20 }), Principal.Human("priya"), InitiatorKind.Human);
        Assert.Equal(("RestockThreshold", "10", "20"), ok.Diff.Changes.Single().Fields.Select(f => (f.Field, f.Before, f.After)).Single());
        var ex = await Assert.ThrowsAsync<VetoableForbiddenException>(() => vetoable.ProposeAsync(Edit(sp, new { Name = "Watch" }), Principal.Human("priya"), InitiatorKind.Human));
        Assert.Equal("'CatalogItem.Name' is not open to direct edits: change it through the app's own action.", ex.Message);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => vetoable.ProposeAsync(Edit(sp, new { AvailableStock = 1 }), Principal.Human("sam").Via(Principal.Agent("agent:x")), InitiatorKind.Agent));
    }

    [Fact]
    public async Task A_direct_edit_of_a_money_field_needs_the_approvals_money_needs()
    {
        var (sp, db) = Start(Marked);
        await using var _ = sp; await using var __ = db;
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var price = await vetoable.ProposeAsync(Edit(sp, new { Price = 116 }), Principal.Human("sam"), InitiatorKind.Human);
        Assert.Equal((ActionCategory.Money, 2), (price.Action.Category, price.RequiredApprovals));
        var threshold = await vetoable.ProposeAsync(Edit(sp, new { RestockThreshold = 5 }), Principal.Human("sam"), InitiatorKind.Human);
        Assert.Equal((ActionCategory.Ordinary, 1), (threshold.Action.Category, threshold.RequiredApprovals));
    }

    [Fact]
    public async Task Startup_says_which_actions_also_change_the_entity_and_the_first_overlap_is_logged_once()
    {
        var log = new Lines();
        var (sp, db) = Start(Marked, log);
        await using var _ = sp; await using var __ = db;
        var health = sp.GetRequiredService<VetoableHealth>();
        Assert.NotNull(sp.GetRequiredService<SemanticModel>());
        Assert.Contains("CatalogItem: Price and RestockThreshold are edited directly and also through price.change and stock.add. A direct edit does not run those actions' rules or events.", health.Notes);

        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var registry = sp.GetRequiredService<ActionRegistry>();
        await vetoable.ProposeAsync(registry.Call("stock.add", new { id = 99, quantity = 7 }), Principal.Human("sam"), InitiatorKind.Human); // not a marked field
        await vetoable.ProposeAsync(registry.Call("price.change", new { id = 99, price = 115m }), Principal.Human("sam"), InitiatorKind.Human);
        await vetoable.ProposeAsync(registry.Call("price.change", new { id = 99, price = 117m }), Principal.Human("sam"), InitiatorKind.Human);
        Assert.Equal(["price.change|CatalogItem.Price"], sp.GetRequiredService<DirectEditWatch>().Said);
        Assert.Single(log.All, l => l.StartsWith("Warning: price.change changes CatalogItem.Price"));
        Assert.False(health.Degraded); // a warning in the log, not a health problem
    }

    [Theory]
    [InlineData("""{ "agents": { "agent:purchasing": { "actions": ["vetoable.update_fields", "price.change"] } } }""", true)]
    [InlineData("""{ "agents": { "agent:purchasing": { "actions": ["price.change"] } } }""", false)]
    [InlineData("""{ "agents": { "agent:purchasing": { "actions": ["vetoable.update_fields"] } }, "entities": { "CatalogItem": { "fields": { "Price": { "directEdit": true } } } } }""", false)]
    public async Task A_profile_that_names_the_field_edit_without_a_marked_field_is_warned_at_startup(string json, bool warned)
    {
        var (sp, db) = Start(json);
        await using var _ = sp; await using var __ = db;
        Assert.NotNull(sp.GetRequiredService<SemanticModel>());
        var health = sp.GetRequiredService<VetoableHealth>();
        Assert.Equal(warned, health.Warnings.Any(w => w.StartsWith("The profile of agent:purchasing names vetoable.update_fields, but no field is marked directEdit")));
        Assert.Equal(warned, health.Degraded);
    }

    [Theory]
    [InlineData("""{ "Name": { "directEdit": true, "readOnly": true } }""", "it is read-only")]
    [InlineData("""{ "Name": { "directEdit": true, "hidden": true } }""", "it is hidden or not shown")]
    [InlineData("""{ "Id": { "directEdit": true } }""", "it is a key")]
    public void A_marked_field_that_cannot_be_edited_stops_startup(string fields, string why)
    {
        var (sp, db) = Start($$"""{ "entities": { "CatalogItem": { "fields": {{fields}} } } }""");
        using var _ = sp; using var __ = db;
        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<SemanticModel>());
        Assert.Contains(why, ex.Message);
    }
}
