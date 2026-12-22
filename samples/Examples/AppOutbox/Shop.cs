using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
}

/// <summary>The app's own outbox: the row of eShop's event log, as its EF event log writes it.</summary>
public sealed class IntegrationEventLogEntry
{
    [Key] public Guid EventId { get; set; }
    public string EventTypeName { get; set; } = "";
    public int State { get; set; }          // 0: not published yet, 1: published
    public int TimesSent { get; set; }
    public DateTime CreationTime { get; set; }
    public string Content { get; set; } = "";
    public string TransactionId { get; set; } = "";
}

public sealed record ProductPriceChangedIntegrationEvent(Guid Id, DateTime CreationDate, int ProductId, decimal NewPrice, decimal OldPrice);

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<IntegrationEventLogEntry> IntegrationEventLogs => Set<IntegrationEventLogEntry>();
}

/// <summary>The app's own message bus (RabbitMQ, Service Bus, ...).</summary>
public interface IEventBus
{
    Task PublishAsync(string eventType, string content, CancellationToken ct);
}

/// <summary>A stand-in for the bus, so the example runs alone: it logs what it would publish.</summary>
public sealed class LogBus(ILogger<LogBus> log) : IEventBus
{
    public Task PublishAsync(string eventType, string content, CancellationToken ct)
    {
        log.LogInformation("BUS published {Type}: {Content}", eventType, content);
        return Task.CompletedTask;
    }
}
