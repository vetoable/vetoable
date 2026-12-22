using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>Puts a label on an order: the change is one row of the many-to-many join table and nothing else.</summary>
public sealed class LabelActions(ShopDb db)
{
    [AgentAction("orders.label", Description = "Put a label on an order")]
    public async Task Put(int orderId, int labelId, CancellationToken ct)
    {
        var order = await db.Orders.Include(o => o.Labels).SingleAsync(o => o.Id == orderId, ct);
        order.Labels.Add(await db.Labels.SingleAsync(l => l.Id == labelId, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("orders.unlabel", Description = "Take a label off an order")]
    public async Task Take(int orderId, int labelId, CancellationToken ct)
    {
        var order = await db.Orders.Include(o => o.Labels).SingleAsync(o => o.Id == orderId, ct);
        order.Labels.RemoveAll(l => l.Id == labelId);
        await db.SaveChangesAsync(ct);
    }
}
