using Microsoft.EntityFrameworkCore;
using NorthwindOps;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Api;

/// <summary>The shop's order page (design v2 screens 1 and 4) and an order's history (screen 5).</summary>
public static class Orders
{
    /// <summary>GET /sandbox/orders/{id}: the order with its lines; 404 for an order the shop does not have.</summary>
    public static async Task<IResult> GetAsync(IServiceProvider services, int id, CancellationToken ct)
    {
        var db = services.GetRequiredService<OpsContext>();
        var order = await db.Orders.AsNoTracking().Where(o => o.Id == id)
            .Select(o => new { o.Id, o.CustomerId, o.Customer!.Company, o.Customer.ContactName, o.OrderedOn, o.Total })
            .SingleOrDefaultAsync(ct);
        if (order is null) return Results.Problem(detail: $"Order {id} does not exist.", statusCode: StatusCodes.Status404NotFound);
        var lines = await db.OrderLines.AsNoTracking().Where(l => l.OrderId == id).OrderBy(l => l.Id)
            .Select(l => new OrderLineView(l.Id, l.Product, l.Quantity, l.Amount, l.Refunded)).ToListAsync(ct);
        var (refunded, status) = await OrderRefunds.ReadAsync(db, id, ct);
        return Results.Ok(new OrderDetail(order.Id, order.CustomerId, order.Company, order.ContactName, order.OrderedOn, order.Total, refunded, status, lines));
    }

}
