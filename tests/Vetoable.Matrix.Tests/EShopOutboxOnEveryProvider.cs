using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests.EShop;

public sealed class EsCatalogItem { public int Id { get; set; } public string Name { get; set; } = ""; public decimal Price { get; set; } }
public sealed class EsSetting { public int Id { get; set; } public decimal Discount { get; set; } }

/// <summary>eShop's IntegrationEventLogEntry, as the EF event log writes it.</summary>
public sealed class IntegrationEventLogEntry
{
    [Key] public Guid EventId { get; set; }
    public string EventTypeName { get; set; } = "";
    public int State { get; set; }
    public int TimesSent { get; set; }
    public DateTime CreationTime { get; set; }
    public string Content { get; set; } = "";
    public string TransactionId { get; set; } = "";
}

public sealed class EsCatalogDb(DbContextOptions<EsCatalogDb> o) : DbContext(o)
{
    public DbSet<EsCatalogItem> CatalogItems => Set<EsCatalogItem>();
    public DbSet<EsSetting> Settings => Set<EsSetting>();
    public DbSet<IntegrationEventLogEntry> IntegrationEventLogs => Set<IntegrationEventLogEntry>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<IntegrationEventLogEntry>().Property(e => e.EventId).ValueGeneratedNever();
        b.Entity<EsCatalogItem>().Property(e => e.Id).ValueGeneratedNever();
        b.Entity<EsCatalogItem>().Property(e => e.Price).HasPrecision(18, 2);
        b.Entity<EsSetting>().Property(e => e.Id).ValueGeneratedNever();
        b.Entity<EsSetting>().Property(e => e.Discount).HasPrecision(18, 2);
    }
}

/// <summary>eShop's price change: the action joins the run's transaction and writes the event log row; publishing is an effect.</summary>
public sealed class EsCatalogActions(EsCatalogDb db, IVetoableOutbox outbox)
{
    [AgentAction("catalog.price")]
    public async Task ChangePrice(int id, decimal price, CancellationToken ct)
    {
        var item = await db.CatalogItems.SingleAsync(i => i.Id == id, ct);
        var discount = (await db.Settings.SingleAsync(s => s.Id == 1, ct)).Discount; // only in the payload
        var old = item.Price;
        item.Price = price;
        var evt = new { Id = Guid.NewGuid(), CreationDate = DateTime.UtcNow, ProductId = id, NewPrice = price, OldPrice = old, Discount = discount };
        db.IntegrationEventLogs.Add(new IntegrationEventLogEntry
        {
            EventId = evt.Id, EventTypeName = "eShop.Catalog.API.IntegrationEvents.Events.ProductPriceChangedIntegrationEvent",
            CreationTime = evt.CreationDate, Content = JsonSerializer.Serialize(evt), TransactionId = db.Database.CurrentTransaction!.TransactionId.ToString(),
        });
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("publish", $"Publish the price change of {id}");
    }

    /// <summary>Changes an existing log row: an updated field is never volatile.</summary>
    [AgentAction("catalog.touch_log")]
    public async Task TouchLog(CancellationToken ct)
    {
        (await db.IntegrationEventLogs.SingleAsync(ct)).TransactionId = Guid.NewGuid().ToString(); // new every run, but an update
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>ADR 0021 §1 on every provider: eShop's outbox recipe applies; an updated field or a moved payload value still goes Stale.</summary>
[Collection("db")]
public class EShopOutboxOnEveryProvider(Databases dbs)
{
    private static readonly Principal Sam = Principal.Human("sam"), Priya = Principal.Human("priya");

    private static ServiceProvider Host(Action<DbContextOptionsBuilder> use)
    {
        var s = new ServiceCollection();
        s.AddDbContext<EsCatalogDb>(o => use(o));
        s.AddScoped<EsCatalogActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<EsCatalogDb>(v => v.AddActions<EsCatalogActions>());
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EsCatalogDb>();
        db.Database.EnsureCreated();
        db.CatalogItems.Add(new EsCatalogItem { Id = 99, Name = "Adventurer GPS Watch", Price = 199.99m });
        db.Settings.Add(new EsSetting { Id = 1, Discount = 0m });
        db.SaveChanges();
        return sp;
    }

    private static T Db<T>(ServiceProvider sp, Func<EsCatalogDb, T> read) { using var scope = sp.CreateScope(); return read(scope.ServiceProvider.GetRequiredService<EsCatalogDb>()); }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_price_change_with_its_event_log_row_applies(Provider p)
    {
        await using var sp = Host(dbs.Fresh(p));
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var cs = await vetoable.ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call("catalog.price", new { id = 99, price = 189.99m }), Sam, InitiatorKind.Human);
        var log = cs.Diff.Changes.Single(c => c.Entity == "IntegrationEventLogEntry");
        Assert.Equal("+1", log.Key); // its key is new every run: shown like a generated one
        var fields = log.Fields.ToDictionary(f => f.Field, f => f.After);
        Assert.Equal(VolatileColumns.Placeholder, fields["EventId"]);
        Assert.Equal(VolatileColumns.Placeholder, fields["CreationTime"]);
        Assert.Equal(VolatileColumns.Placeholder, fields["TransactionId"]);
        var content = JsonDocument.Parse(fields["Content"]!).RootElement;
        Assert.Equal((VolatileColumns.Placeholder, VolatileColumns.Placeholder, 189.99m), (content.GetProperty("Id").GetString(), content.GetProperty("CreationDate").GetString(), content.GetProperty("NewPrice").GetDecimal()));

        var done = await vetoable.ApproveAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Applied, done.Status); // not Stale: the new Guid, date and transaction id are not compared
        var written = Db(sp, db => db.IntegrationEventLogs.Single());
        var applied = done.AppliedDiff!.Changes.Single(c => c.Entity == "IntegrationEventLogEntry");
        Assert.Equal(written.EventId.ToString(), applied.Key); // the applied diff holds the real values
        Assert.Contains(written.EventId.ToString(), applied.Fields.Single(f => f.Field == "Content").After, StringComparison.OrdinalIgnoreCase);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task An_updated_log_row_and_a_moved_payload_value_still_go_stale(Provider p)
    {
        await using var sp = Host(dbs.Fresh(p));
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var actions = sp.GetRequiredService<ActionRegistry>();

        // A value in the payload only (the discount) moves between proposal and apply: the payload is still fingerprinted.
        var price = await vetoable.ProposeAsync(actions.Call("catalog.price", new { id = 99, price = 189.99m }), Sam, InitiatorKind.Human);
        Db(sp, db => db.Settings.Where(s => s.Id == 1).ExecuteUpdate(u => u.SetProperty(s => s.Discount, 5m)));
        var stale = await vetoable.ApproveAsync(price.Id, Priya);
        Assert.Equal(ChangeSetStatus.Stale, stale.Status);
        Assert.Equal(("would-be", "IntegrationEventLogEntry", "Content"), (stale.Moved!.Kind, stale.Moved.Entity, stale.Moved.Field)); // the payload moved (ADR 0021 §4)

        // An existing log row's transaction id changes on every run, but it is an update, never volatile.
        Db(sp, db => { db.IntegrationEventLogs.Add(new IntegrationEventLogEntry { EventId = Guid.NewGuid(), CreationTime = DateTime.UtcNow, Content = "{}", TransactionId = "t" }); return db.SaveChanges(); });
        var touch = await vetoable.ProposeAsync(actions.Call("catalog.touch_log", new { }), Sam, InitiatorKind.Human);
        var touched = await vetoable.ApproveAsync(touch.Id, Priya);
        Assert.Equal(ChangeSetStatus.Stale, touched.Status);
        Assert.Equal(("TransactionId", false), (touched.Moved!.Field, touched.Moved.AddedRow)); // an update: never volatile, no hint
    }
}
