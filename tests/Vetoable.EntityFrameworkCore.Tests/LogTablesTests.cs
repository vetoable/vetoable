using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>eShop's integration-event log, by its own names.</summary>
public sealed class IntegrationEventLogEntry { public Guid EventId { get; set; } public string Content { get; set; } = ""; public int State { get; set; } }
/// <summary>An outbox under a class name of its own: known by its table.</summary>
public sealed class Envelope { public int Id { get; set; } public string Body { get; set; } = ""; }
/// <summary>An outbox the app decided agents may read.</summary>
public sealed class OutboxRecord { public int Id { get; set; } public string Body { get; set; } = ""; }
/// <summary>Not a log, though it has "event" in its name.</summary>
public sealed class EventVenue { public int Id { get; set; } public string Name { get; set; } = ""; }

public sealed class LogsDb(DbContextOptions<LogsDb> o) : DbContext(o)
{
    public DbSet<CatalogItem> Items => Set<CatalogItem>();
    public DbSet<IntegrationEventLogEntry> EventLog => Set<IntegrationEventLogEntry>();
    public DbSet<Envelope> Envelopes => Set<Envelope>();
    public DbSet<OutboxRecord> OutboxRecords => Set<OutboxRecord>();
    public DbSet<EventVenue> Venues => Set<EventVenue>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<CatalogItem>().Property(i => i.Id).ValueGeneratedNever();
        b.Entity<IntegrationEventLogEntry>().HasKey(e => e.EventId);
        b.Entity<IntegrationEventLogEntry>().ToTable("IntegrationEventLog");
        b.Entity<Envelope>().ToTable("wolverine_outgoing_envelopes");
    }
}

/// <summary>The price change saves its event in the same transaction, as eShop does.</summary>
public sealed class LoggedPrices(LogsDb db)
{
    [AgentAction("price.change_logged")]
    public async Task ChangePrice(int id, decimal price)
    {
        (await db.Items.FindAsync(id))!.Price = price;
        db.EventLog.Add(new IntegrationEventLogEntry { EventId = Guid.Parse("00000000-0000-0000-0000-000000000001"), Content = $"price {price}" });
        await db.SaveChangesAsync();
    }
}

/// <summary>ADR 0019 §6: the app's event-log and outbox tables are hidden from agents by default, never from people's diffs.</summary>
public class LogTablesTests
{
    private static (ServiceProvider Sp, SqliteConnection Db) Start(string? json = null)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var s = new ServiceCollection();
        s.AddDbContext<LogsDb>(o => o.UseSqlite(connection));
        s.AddScoped<LoggedPrices>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<LogsDb>(v => { v.AddActions<LoggedPrices>(); if (json is not null) v.UseJson(json); });
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogsDb>();
        db.Database.EnsureCreated();
        db.Items.Add(new CatalogItem { Id = 1, Name = "Adventurer GPS Watch", Price = 109.99m });
        db.SaveChanges();
        return (sp, connection);
    }

    [Fact]
    public async Task Log_tables_are_hidden_by_name_and_by_table_and_startup_says_so()
    {
        var (sp, db) = Start("""{ "entities": { "OutboxRecord": { "hidden": false } } }""");
        await using var _ = sp; await using var __ = db;
        var names = sp.GetRequiredService<SemanticModel>().Entities.Select(e => e.Name).Order().ToList();
        Assert.Equal(["CatalogItem", "EventVenue", "OutboxRecord"], names); // hidden: false wins
        Assert.Contains(sp.GetRequiredService<VetoableHealth>().Notes, n => n ==
            "Hidden from agents as the app's event log or outbox: Envelope (its table wolverine_outgoing_envelopes), IntegrationEventLogEntry (its name IntegrationEventLogEntry). \"hidden\": false in vetoable.json shows one again.");
    }

    [Fact]
    public async Task People_still_see_the_log_row_a_change_writes()
    {
        var (sp, db) = Start();
        await using var _ = sp; await using var __ = db;
        var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(
            sp.GetRequiredService<ActionRegistry>().Call("price.change_logged", new { id = 1, price = 115m }), Principal.Human("sam"), InitiatorKind.Human);
        Assert.Equal(["CatalogItem", "IntegrationEventLogEntry"], cs.Diff.Changes.Select(c => c.Entity).Order());
        Assert.DoesNotContain(sp.GetRequiredService<SemanticModel>().Entities, e => e.Name == "OutboxRecord");
    }

    [Theory]
    [InlineData("MassTransit.EntityFrameworkCore", "InboxState", "from MassTransit")]
    [InlineData("DotNetCore.CAP.PostgreSql", "Published", "from DotNetCore.CAP")]
    [InlineData("NServiceBus.Persistence.Sql", "Row", "from NServiceBus")]
    [InlineData("Wolverine.EntityFrameworkCore", "Row", "from Wolverine")]
    [InlineData("IntegrationEventLogEF", "Row", "from IntegrationEventLogEF")]
    [InlineData("Shop.Domain", "DomainEvents", "its name DomainEvents")]
    [InlineData("Shop.Domain", "OutboxState", "its name OutboxState")]
    [InlineData("Shop.Domain", "Event", null)]
    [InlineData("Shop.Domain", "OutboxPolicy", null)]
    [InlineData("MassTransitionPlanner", "Row", null)] // a prefix of a word is not the library
    public void Libraries_by_assembly_and_exact_names(string assembly, string type, string? why)
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assembly), AssemblyBuilderAccess.Run).DefineDynamicModule(assembly);
        var clr = module.DefineType($"{assembly}.{type}", TypeAttributes.Public).CreateType();
        Assert.Equal(why, LogTables.Why(clr, table: null));
    }
}
