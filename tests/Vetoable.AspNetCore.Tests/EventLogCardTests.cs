using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests.EventLog;

public sealed class Product { public int Id { get; set; } [Sensitive] public string Supplier { get; set; } = ""; public decimal Price { get; set; } }
public sealed class IntegrationEventLogEntry
{
    [Key] public Guid EventId { get; set; }
    public string EventTypeName { get; set; } = "";
    public DateTime CreationTime { get; set; }
    public string Content { get; set; } = "";
    public string TransactionId { get; set; } = "";
}
public sealed class ProductDb(DbContextOptions<ProductDb> o) : DbContext(o)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<IntegrationEventLogEntry> Log => Set<IntegrationEventLogEntry>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<IntegrationEventLogEntry>().Property(e => e.EventId).ValueGeneratedNever();
        b.Entity<Product>().Property(e => e.Id).ValueGeneratedNever();
    }
}
public sealed class ProductActions(ProductDb db)
{
    [AgentAction("products.price")]
    public async Task Price(int id, decimal price, CancellationToken ct)
    {
        var p = await db.Products.SingleAsync(x => x.Id == id, ct);
        p.Price = price;
        var evt = new { Id = Guid.NewGuid(), CreationDate = DateTime.UtcNow, ProductId = id, NewPrice = price, p.Supplier };
        db.Log.Add(new IntegrationEventLogEntry { EventId = evt.Id, EventTypeName = "eShop.Catalog.API.IntegrationEvents.Events.ProductPriceChangedIntegrationEvent",
            CreationTime = evt.CreationDate, Content = JsonSerializer.Serialize(evt), TransactionId = db.Database.CurrentTransaction!.TransactionId.ToString() });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>ADR 0021 §2: an inserted event-log row reads "Will notify: ProductPriceChanged", its payload behind the safety net.</summary>
public class EventLogCardTests
{
    [Fact]
    public async Task An_event_log_row_reads_as_one_line_and_its_payload_masks_sensitive_values()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        conn.Open();
        var s = new ServiceCollection();
        s.AddDbContext<ProductDb>(o => o.UseSqlite(conn));
        s.AddScoped<ProductActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<ProductDb>(v => v.AddActions<ProductActions>());
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProductDb>();
            db.Database.EnsureCreated();
            db.Products.Add(new Product { Id = 99, Supplier = "Contoso Outdoor", Price = 199.99m });
            db.SaveChanges();
        }
        var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call("products.price", new { id = 99, price = 189.99m }),
            Principal.Human("sam"), InitiatorKind.Human);
        var card = await PeopleView.ShowAsync(sp, Principal.Human("priya"), cs, readNow: true, default);
        var log = card.Changes.Single(c => c.Entity == "IntegrationEventLogEntry");
        Assert.Equal("Will notify: ProductPriceChanged", log.Notice);
        Assert.Contains("\"NewPrice\":189.99", log.Payload);
        Assert.Contains("(set when applied)", log.Payload);
        Assert.DoesNotContain("Contoso Outdoor", log.Payload); // the value safety net
        Assert.Contains(log.Fields, f => f.Field == "EventTypeName"); // the raw fields stay in the full diff
        Assert.Null(card.Changes.Single(c => c.Entity == "Product").Notice);
        conn.Dispose();
    }
}
