// The SQLite cases of tests/Vetoable.Matrix.Tests/S2RecheckTests.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Xunit.Abstractions;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

public sealed class S2RecheckActions(ShopDb db, IVetoableOutbox outbox)
{
    /// <summary>Misuse: a Ref written into a column instead of an effect.</summary>
    [AgentAction("s2r.ref_in_field")]
    public async Task RefInField(CancellationToken ct)
    {
        var refund = new Refund { OrderId = 1048, Amount = 1m, Reason = "r" };
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct);
        (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "refund " + outbox.Ref(refund);
        await db.SaveChangesAsync(ct);
    }
}

// Sprint 2 recheck (after PR #44). "Holds_" = safe behaviour (red = hole), "Probe_" = measurement.
public class S2RecheckTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Holds_a_customers_name_that_looks_like_a_ref_token_does_not_block_a_refund()
    {
        await using var shop = new Shop(true);
        shop.Query(db => { db.Orders.Single(o => o.Id == 1048).Customer = "{{ref Sam}}"; return db.SaveChanges(); });
        var ex = await Record.ExceptionAsync(() => shop.Vetoable.ProposeAsync(
            shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "damaged" }), Principal.Human("jordan"), InitiatorKind.Human));
        output.WriteLine(ex?.Message ?? "proposed");
        Assert.Null(ex);
    }

    [Fact]
    public async Task Holds_a_ref_written_into_a_column_is_refused_with_a_reason()
    {
        await using var shop = new Shop(true, extra: s => s.AddScoped<S2RecheckActions>(), configureVetoable: v => v.AddActions<S2RecheckActions>());
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("s2r.ref_in_field", new { }), Principal.Human("priya"), InitiatorKind.Human));
        Assert.Contains("Ref is for effects", ex.Message); // sprint 3: no false Stale without a reason (B4)
    }
}
