// The SQLite cases of tests/Vetoable.Matrix.Tests/OutboxFieldOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

public sealed class FieldActions(ShopDb db, IVetoableOutbox outbox)
{
    /// <summary>A notice naming the order's customer and the reason of the refund it creates: references, not values.</summary>
    [AgentAction("x12.notice")]
    public async Task Notice(int orderId, CancellationToken ct)
    {
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        var refund = new Refund { OrderId = orderId, Amount = 1m, Reason = "goodwill \"x\"" };
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("notice", $"To {outbox.Field(order, o => o.Customer)}: {outbox.Field(refund, r => r.Reason)} ({outbox.Ref(refund)})",
            JsonSerializer.Serialize(new { to = outbox.Field(order, o => o.Customer), reason = outbox.Field(refund, r => r.Reason) }));
    }
}

public sealed class Notices : IVetoableEffectHandler
{
    public ConcurrentQueue<OutboxMessage> Got { get; } = new();
    public string Kind => "notice";
    public Task HandleAsync(OutboxMessage message, CancellationToken ct) { Got.Enqueue(message); return Task.CompletedTask; }
}

/// <summary>ADR 0016 §12: a field an effect names is stored as a reference and read at delivery, on every provider.</summary>
[Collection("sqlite-db")]
public class OutboxFieldOnEveryProvider(Databases dbs)
{
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private (Shop Shop, Notices Notices) Shop(Provider p)
    {
        var notices = new Notices();
        var shop = new Shop(true, useDatabase: dbs.Fresh(p),
            extra: s => { s.AddScoped<FieldActions>(); s.AddSingleton<IVetoableEffectHandler>(notices); s.AddVetoableBackground<ShopDb>(); },
            configureVetoable: v => v.AddActions<FieldActions>());
        return (shop, notices);
    }

    private static async Task DeliverAsync(Shop shop)
    {
        var d = new VetoableDispatcher<ShopDb>(shop.Services.GetRequiredService<IServiceScopeFactory>(), shop.Services.GetRequiredService<IVetoableClock>(),
            shop.Services.GetRequiredService<VetoableBackgroundOptions>());
        for (var i = 0; i < 5; i++) await d.DispatchOnceAsync(default);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_handler_gets_the_values_after_apply_and_nothing_stored_holds_them(Provider p)
    {
        var (shop, notices) = Shop(p);
        await using var _ = shop;
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("x12.notice", new { orderId = 1048 }), Priya, InitiatorKind.Human);
        Assert.Equal("To {{field Order 1048 Customer}}: {{field Refund +1 Reason}} ({{ref Refund +1}})", Assert.Single(cs.Diff.Effects).Description);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Marcus)).Status);

        var realId = shop.Query(db => db.Refunds.Single().Id).ToString();
        var row = Assert.Single(shop.Query(db => db.Set<OutboxRow>().Where(o => o.Kind == "notice").ToList()));
        Assert.Equal($"To {{{{field Order 1048 Customer}}}}: {{{{field Refund {realId} Reason}}}} ({realId})", row.Description); // the real key, still no value
        Assert.DoesNotContain("Sam", row.PayloadJson);

        await DeliverAsync(shop);
        var got = Assert.Single(notices.Got);
        Assert.Equal($"To Sam: goodwill \"x\" ({realId})", got.Description);
        var payload = JsonDocument.Parse(got.PayloadJson).RootElement; // still valid JSON, the quote escaped
        Assert.Equal(("Sam", "goodwill \"x\""), (payload.GetProperty("to").GetString(), payload.GetProperty("reason").GetString()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_row_gone_before_delivery_fails_the_delivery(Provider p)
    {
        var (shop, notices) = Shop(p);
        await using var _ = shop;
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("x12.notice", new { orderId = 1048 }), Priya, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        shop.Query(db => db.Refunds.ExecuteDelete());
        await DeliverAsync(shop);
        Assert.Empty(notices.Got);
        var row = Assert.Single(shop.Query(db => db.Set<OutboxRow>().Where(o => o.Kind == "notice").ToList()));
        Assert.Equal((OutboxState.Pending, nameof(InvalidOperationException)), (row.State, row.LastError)); // retried later
    }

    [Fact]
    public async Task Outside_a_run_Field_is_the_value_no_one_reviews_it()
    {
        await using var shop = new Shop(true);
        using var scope = shop.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        var outbox = scope.ServiceProvider.GetRequiredService<IVetoableOutbox>();
        var order = db.Orders.Single(o => o.Id == 1048);
        Assert.Equal(("Sam", "20"), (outbox.Field(order, o => o.Customer), outbox.Field(order, o => o.Paid)));
        Assert.Throws<ArgumentException>(() => outbox.Field(order, o => o.Customer.Length)); // one field of the row
    }
}
