using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NorthwindOps;
using Vetoable;
using Vetoable.EntityFrameworkCore;

namespace NorthwindOps.Tests;

/// <summary>
/// The shop's own refund rules (RefundService), tested in the sample itself because customers copy it: refunds are per item
/// (order line) - its refunds together never more than the item cost - and never more than the order's total. Two different
/// lines at the same price are two items.
/// </summary>
public sealed class RefundRuleTests : IAsyncLifetime
{
    private SqliteConnection _keep = null!;
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        _keep = new SqliteConnection($"Data Source=rules{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await _keep.OpenAsync();
        var s = new ServiceCollection();
        s.AddLogging();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers:0", "nora")]).Build());
        s.AddNorthwindOps(o => o.UseSqlite(_keep.ConnectionString));
        _services = s.BuildServiceProvider();
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
        await db.Database.EnsureCreatedAsync();
        OpsContext.Seed(db);
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _keep.DisposeAsync();
    }

    /// <summary>Two new lines at the same price on order 10250 (its total grows with them).</summary>
    private async Task<(int A, int B)> TwinsAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
        var a = new OrderLine { OrderId = 10250, Product = "Candle, red", Quantity = 1, Amount = 12.00m };
        var b = new OrderLine { OrderId = 10250, Product = "Candle, white", Quantity = 1, Amount = 12.00m };
        db.OrderLines.AddRange(a, b);
        (await db.Orders.SingleAsync(o => o.Id == 10250)).Total += 24.00m;
        await db.SaveChangesAsync();
        return (a.Id, b.Id);
    }

    private async Task<string?> RefundAsync(int order, decimal amount, int? line)
    {
        await using var scope = _services.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<RefundService>().IssueRefund(order, amount, "test", line);
            return null;
        }
        catch (BusinessRuleException ex) { return ex.Message; }
    }

    [Fact]
    public async Task A_second_line_at_the_same_price_is_another_item_and_is_refunded()
    {
        var (a, b) = await TwinsAsync();
        Assert.Null(await RefundAsync(10250, 12.00m, a));
        Assert.Null(await RefundAsync(10250, 12.00m, b));
    }

    /// <summary>QA T4: several partial refunds of one item, as long as together they stay within its price.</summary>
    [Fact]
    public async Task Partial_refunds_of_one_item_add_up_to_its_price_and_no_further()
    {
        var (a, _) = await TwinsAsync();
        Assert.Null(await RefundAsync(10250, 5.00m, a));
        Assert.Equal("The Candle, red on order 10250 cost $12.00 and $5.00 of it is already refunded: at most $7.00 more.", await RefundAsync(10250, 7.01m, a));
        Assert.Null(await RefundAsync(10250, 7.00m, a));
        Assert.Equal("The Candle, red on order 10250 is already fully refunded: no need for another.", await RefundAsync(10250, 0.01m, a));
    }

    [Fact]
    public async Task An_amount_above_the_line_price_is_refused()
    {
        var (a, _) = await TwinsAsync();
        Assert.Equal("The Candle, red on order 10250 cost $12.00; a refund for it can't be more.", await RefundAsync(10250, 12.01m, a));
        Assert.Null(await RefundAsync(10250, 12.00m, a)); // and nothing was refunded by the refused try
    }

    [Fact]
    public async Task A_line_of_another_order_is_refused_and_the_order_total_still_holds()
    {
        var (a, _) = await TwinsAsync();
        Assert.Equal($"Order 10249 has no line {a}.", await RefundAsync(10249, 1.00m, a));
        Assert.Equal("Order 10249 was $612.30; $0.00 is already refunded.", await RefundAsync(10249, 612.31m, null));
    }

    /// <summary>Proposes a refund through Vetoable (as Priya), as the assistant does; nothing is written until approved.</summary>
    private async Task<ChangeSet> ProposeAsync(int order, decimal amount, int? line)
    {
        var call = _services.GetRequiredService<ActionRegistry>().Call("refunds.issue", new { orderId = order, amount, reason = "test", orderLineId = line });
        return await _services.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("priya"), InitiatorKind.Human, default);
    }

    private async Task<ChangeSet> ApproveAsync(ChangeSet cs)
    {
        var vetoable = _services.GetRequiredService<ChangeSetService>();
        var approved = await vetoable.ApproveAsync(cs.Id, Principal.Human("nora"));
        return approved.Status == ChangeSetStatus.Approved ? await vetoable.ApplyAsync(cs.Id, Principal.Human("nora")) : approved;
    }

    private async Task<T> ReadAsync<T>(Func<OpsContext, Task<T>> read)
    {
        await using var scope = _services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<OpsContext>());
    }

    /// <summary>
    /// QA N2: refunds for different items of one order wait side by side, and approving one does not make the other stale - no
    /// refund writes a total shared by the whole order; the order's refunded amount and status are read from its items.
    /// </summary>
    [Fact]
    public async Task Refunds_for_two_items_of_one_order_both_apply_whichever_is_approved_first()
    {
        var lines = await ReadAsync(db => db.OrderLines.Where(l => l.OrderId == 10249).OrderBy(l => l.Id).ToListAsync());
        var vase = await ProposeAsync(10249, lines[0].Amount, lines[0].Id);
        var napkins = await ProposeAsync(10249, lines[1].Amount, lines[1].Id);
        Assert.Equal(ChangeSetStatus.Applied, (await ApproveAsync(napkins)).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await ApproveAsync(vase)).Status);
        var order = await ReadAsync(db => OrderRefunds.ReadAsync(db, 10249, default));
        Assert.Equal((lines[0].Amount + lines[1].Amount, "Partly refunded"), (order.Refunded, order.Status));
    }

    /// <summary>The same item twice: the first applies; the second, approved after it, applies nothing (the shop's rule at apply).</summary>
    [Fact]
    public async Task Two_refunds_waiting_for_the_same_item_the_second_applies_nothing()
    {
        var line = await ReadAsync(db => db.OrderLines.Where(l => l.OrderId == 10249).OrderBy(l => l.Id).FirstAsync());
        var first = await ProposeAsync(10249, line.Amount, line.Id);
        var second = await ProposeAsync(10249, 10m, line.Id);
        Assert.Equal(ChangeSetStatus.Applied, (await ApproveAsync(first)).Status);
        var after = await ApproveAsync(second);
        Assert.NotEqual(ChangeSetStatus.Applied, after.Status);
        Assert.Equal(line.Amount, await ReadAsync(db => db.OrderLines.Where(l => l.Id == line.Id).Select(l => l.Refunded).SingleAsync()));
    }
}
