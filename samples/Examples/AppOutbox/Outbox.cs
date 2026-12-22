using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vetoable;

// The two pieces of docs/recipes/app-outbox.md: the app's method, and the handler that publishes after an applied change commits.

// snippet: action
public sealed class PriceService(ShopContext db, IVetoableOutbox outbox, IEventBus bus)
{
    [AgentAction("catalog.update-price", Label = "Price", Category = ActionCategory.Money)]
    public async Task UpdatePrice(int productId, decimal price, string? reason = null, CancellationToken ct = default)
    {
        // Join the transaction that is already open (Vetoable's run); open your own only when there is none.
        var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;

        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        var evt = new ProductPriceChangedIntegrationEvent(Guid.NewGuid(), DateTime.UtcNow, productId, price, product.Price);
        product.Price = price;
        var row = new IntegrationEventLogEntry
        {
            EventId = evt.Id,
            EventTypeName = typeof(ProductPriceChangedIntegrationEvent).FullName!,
            CreationTime = evt.CreationDate,
            Content = JsonSerializer.Serialize(evt),
            TransactionId = db.Database.CurrentTransaction!.TransactionId.ToString(),
        };
        db.IntegrationEventLogs.Add(row);
        await db.SaveChangesAsync(ct);

        if (own is null)
        {
            // Inside Vetoable: nothing is published now. After the change is applied, the handler below publishes.
            outbox.Enqueue("publish-events", "Tell the other services about the new price");
            return;
        }
        await own.CommitAsync(ct);       // outside Vetoable: the app's own path, as before
        await own.DisposeAsync();
        await bus.PublishAsync(row.EventTypeName, row.Content, ct);
        row.State = 1;
        row.TimesSent++;
        await db.SaveChangesAsync(ct);
    }
}
// end snippet

// snippet: handler
/// <summary>After an applied change commits: publish the event-log rows not published yet.</summary>
public sealed class PublishEvents(IServiceScopeFactory scopes) : IVetoableEffectHandler
{
    public string Kind => "publish-events";

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IEventBus>();
        foreach (var row in await db.IntegrationEventLogs.Where(e => e.State == 0).ToListAsync(ct))
        {
            await bus.PublishAsync(row.EventTypeName, row.Content, ct);
            row.State = 1;               // published; a second delivery of the same message finds nothing left
            row.TimesSent++;
            await db.SaveChangesAsync(ct);
        }
    }
}
// end snippet
