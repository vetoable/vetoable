using Microsoft.EntityFrameworkCore;
using NorthwindOps;

namespace Vetoable.Sandbox.Tests;

/// <summary>
/// The shop's rule for refunding an item (review A′1, QA T4): by order line, its refunds together never more than the line.
/// Two different lines at the same price are two items; several partial refunds of one item are fine up to its price.
/// </summary>
public sealed class RefundLineTests
{
    private static async Task<string?> RefundAsync(Vetoable.Sandbox.Cells.Cell cell, int order, decimal amount, int? line)
    {
        await using var scope = cell.Services.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<RefundService>().IssueRefund(order, amount, "test", line);
            await scope.ServiceProvider.GetRequiredService<OpsContext>().SaveChangesAsync();
            return null;
        }
        catch (BusinessRuleException ex) { return ex.Message; }
    }

    [Fact]
    public async Task Two_lines_at_the_same_price_are_two_items_and_one_line_is_refunded_up_to_its_price()
    {
        await using var cell = await CellTestKit.Factory().CreateAsync();
        int a, b, vase;
        await using (var scope = cell.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
            vase = (await db.OrderLines.SingleAsync(l => l.OrderId == 10249 && l.Product.StartsWith("Ceramic vase"))).Id;
            var order = await db.Orders.SingleAsync(o => o.Id == 10250);
            var twin1 = new OrderLine { OrderId = 10250, Product = "Candle, red", Quantity = 1, Amount = 12.00m };
            var twin2 = new OrderLine { OrderId = 10250, Product = "Candle, white", Quantity = 1, Amount = 12.00m };
            db.OrderLines.AddRange(twin1, twin2);
            order.Total += 24.00m;
            await db.SaveChangesAsync();
            (a, b) = (twin1.Id, twin2.Id);
        }

        Assert.Null(await RefundAsync(cell, 10250, 12.00m, a));
        Assert.Null(await RefundAsync(cell, 10250, 12.00m, b)); // same price, different item: allowed
        Assert.Equal("The Candle, red on order 10250 is already fully refunded: no need for another.", await RefundAsync(cell, 10250, 5.00m, a)); // same item, nothing left
        Assert.Equal("The Ceramic vase, blue on order 10249 cost $49.90; a refund for it can't be more.", await RefundAsync(cell, 10249, 60.00m, vase));
        Assert.Null(await RefundAsync(cell, 10249, 20.00m, vase)); // a partial refund for the vase...
        Assert.Equal("The Ceramic vase, blue on order 10249 cost $49.90 and $20.00 of it is already refunded: at most $29.90 more.", await RefundAsync(cell, 10249, 30.00m, vase));
        Assert.Null(await RefundAsync(cell, 10249, 29.90m, vase)); // ...and the rest of it
        Assert.Null(await RefundAsync(cell, 10249, 29.90m, null)); // an amount on the whole order: only the order-total rule
        Assert.Equal("Order 10249 has no line 1.", await RefundAsync(cell, 10249, 1.00m, 1)); // line 1 is order 10248's
    }
}
