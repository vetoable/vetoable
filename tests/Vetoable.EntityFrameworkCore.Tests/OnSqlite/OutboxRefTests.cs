// The SQLite cases of tests/Vetoable.Matrix.Tests/OutboxRefTests.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

public sealed class RefActions(ShopDb db, IVetoableOutbox outbox)
{
    /// <summary>A new refund and a receipt that names it: Ref before or after the save.</summary>
    [AgentAction("x10.refund_with_receipt")]
    public async Task RefundWithReceipt(int orderId, bool refBeforeSave, CancellationToken ct)
    {
        var refund = new Refund { OrderId = orderId, Amount = 1m, Reason = "x10" };
        db.Refunds.Add(refund);
        string id;
        if (refBeforeSave) { id = outbox.Ref(refund); await db.SaveChangesAsync(ct); }
        else { await db.SaveChangesAsync(ct); id = outbox.Ref(refund); }
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        outbox.Enqueue("receipt", $"Receipt for refund {id} of order {outbox.Ref(order)}",
            JsonSerializer.Serialize(new { refundId = id, orderId = outbox.Ref(order) }));
    }

    /// <summary>Two new refunds, each named by its own receipt: placeholders must not be mixed up.</summary>
    [AgentAction("x10.two_refunds")]
    public async Task TwoRefunds(CancellationToken ct)
    {
        var a = new Refund { OrderId = 1048, Amount = 1m, Reason = "a" };
        var b = new Refund { OrderId = 1049, Amount = 2m, Reason = "b" };
        db.Refunds.AddRange(a, b);
        var refA = outbox.Ref(a);
        var refB = outbox.Ref(b);
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("receipt", "a", JsonSerializer.Serialize(new { refundId = refA, reason = "a" }));
        outbox.Enqueue("receipt", "b", JsonSerializer.Serialize(new { refundId = refB, reason = "b" }));
    }

    /// <summary>A row whose key holds quotes and a backslash: the payload must stay valid JSON with the exact key.</summary>
    [AgentAction("x10.quoted_key")]
    public async Task QuotedKey(CancellationToken ct)
    {
        var role = new UserRole { UserId = "o\"brien\\x", Role = "a\"b" };
        db.UserRoles.Add(role);
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("audit", "role", JsonSerializer.Serialize(new { key = outbox.Ref(role) }));
    }

    /// <summary>Writes a Ref into a column instead of an effect (retro B4).</summary>
    [AgentAction("x10.ref_in_column")]
    public async Task RefInColumn(CancellationToken ct)
    {
        var refund = new Refund { OrderId = 1048, Amount = 1m, Reason = "x" };
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct);
        refund.Reason = "see " + outbox.Ref(refund);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Refers to a row it never saves.</summary>
    [AgentAction("x10.ref_unsaved")]
    public Task RefUnsaved(CancellationToken ct)
    {
        outbox.Enqueue("receipt", "x", JsonSerializer.Serialize(new { refundId = outbox.Ref(new Refund { OrderId = 1048 }) }));
        return Task.CompletedTask;
    }

    /// <summary>Refers to a row it creates and deletes again.</summary>
    [AgentAction("x10.ref_removed")]
    public async Task RefRemoved(CancellationToken ct)
    {
        var refund = new Refund { OrderId = 1048, Amount = 1m, Reason = "gone" };
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct);
        var id = outbox.Ref(refund);
        db.Refunds.Remove(refund);
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("receipt", "x", JsonSerializer.Serialize(new { refundId = id }));
    }
}

/// <summary>X10, ADR 0004 §7: an effect refers to a row the same change creates; delivered with the real key.</summary>
[Collection("sqlite-db")]
public class OutboxRefTests(Databases dbs)
{
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private Shop Shop(Provider p) =>
        new(true, useDatabase: dbs.Fresh(p), extra: s => s.AddScoped<RefActions>(), configureVetoable: v => v.AddActions<RefActions>());

    private static List<OutboxRow> Effects(Shop shop) =>
        shop.Query(db => db.Set<OutboxRow>().Where(o => o.Kind != OutboxRow.EventKind).OrderBy(o => o.Position).ToList());

    public static IEnumerable<object[]> ProvidersAndOrder()
    {
        foreach (var p in Databases.Providers)
        foreach (var before in new[] { false, true })
            yield return [p, before];
    }

    [Theory, MemberData(nameof(ProvidersAndOrder))]
    public async Task A_new_row_is_shown_as_its_placeholder_and_delivered_with_its_real_key(Provider p, bool refBeforeSave)
    {
        await using var shop = Shop(p);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("x10.refund_with_receipt", new { orderId = 1048, refBeforeSave }), Priya, InitiatorKind.Human);
        var shown = Assert.Single(cs.Diff.Effects);
        Assert.Equal("Receipt for refund {{ref Refund +1}} of order 1048", shown.Description);
        Assert.Equal("{{ref Refund +1}}", JsonDocument.Parse(shown.PayloadJson).RootElement.GetProperty("refundId").GetString());
        Assert.Equal("1048", JsonDocument.Parse(shown.PayloadJson).RootElement.GetProperty("orderId").GetString());

        var done = await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        var realId = shop.Query(db => db.Refunds.Single().Id).ToString();
        var row = Assert.Single(Effects(shop));
        Assert.Equal(realId, JsonDocument.Parse(row.PayloadJson).RootElement.GetProperty("refundId").GetString());
        Assert.Equal($"Receipt for refund {realId} of order 1048", row.Description);
        Assert.Equal(realId, done.AppliedDiff!.Changes.Single(c => c.Entity == "Refund").Key);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Two_new_rows_each_get_their_own_key(Provider p)
    {
        await using var shop = Shop(p);
        // Burn a few ids so the dry-run's keys and apply's keys differ where the database does not reuse them.
        shop.Query(db => { db.Refunds.Add(new Refund { OrderId = 1048, Reason = "burn" }); db.SaveChanges(); db.Refunds.RemoveRange(db.Refunds); return db.SaveChanges(); });
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("x10.two_refunds", new { }), Priya, InitiatorKind.Human);
        Assert.Equal(new[] { "{{ref Refund +1}}", "{{ref Refund +2}}" },
            cs.Diff.Effects.Select(e => JsonDocument.Parse(e.PayloadJson).RootElement.GetProperty("refundId").GetString()).ToArray());
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        var byReason = shop.Query(db => db.Refunds.ToDictionary(r => r.Reason, r => r.Id.ToString()));
        foreach (var row in Effects(shop))
        {
            var payload = JsonDocument.Parse(row.PayloadJson).RootElement;
            Assert.Equal(byReason[payload.GetProperty("reason").GetString()!], payload.GetProperty("refundId").GetString());
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_reference_to_a_row_the_change_does_not_save_is_refused(Provider p)
    {
        await using var shop = Shop(p);
        foreach (var action in new[] { "x10.ref_unsaved", "x10.ref_removed" })
        {
            var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
                shop.Vetoable.ProposeAsync(shop.Actions.Call(action, new { }), Priya, InitiatorKind.Human));
            Assert.Contains("does not save", ex.Message);
        }
        Assert.Empty(Effects(shop));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_key_with_quotes_is_escaped_in_the_payload(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("x10.quoted_key", new { }), Priya, InitiatorKind.Human);
        var payload = JsonDocument.Parse(Assert.Single(cs.Diff.Effects).PayloadJson).RootElement; // still valid JSON
        // The key as diffs show it: a composite key escapes "\\" and "," inside a part (RecordKey, review E2-1).
        Assert.Equal("o\"brien\\\\x,a\"b", payload.GetProperty("key").GetString());
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_ef_store_reads_back_one_changes_events_after_a_version(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("x10.refund_with_receipt", new { orderId = 1048, refBeforeSave = false }), Priya, InitiatorKind.Human);
        var other = await shop.Vetoable.ProposeAsync(shop.Actions.Call("x10.refund_with_receipt", new { orderId = 1049, refBeforeSave = false }), Priya, InitiatorKind.Human);
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var all = await store.GetEventsAsync(cs.Id, 0, default);
        Assert.Equal(Enumerable.Range(1, (int)done.Version).Select(v => (long)v), all.Select(e => e.Version));
        Assert.All(all, e => Assert.Equal(cs.Id, e.Subject));
        Assert.Equal(all.Skip(1).Select(e => e.Id), (await store.GetEventsAsync(cs.Id, 1, default)).Select(e => e.Id));
        Assert.Single(await store.GetEventsAsync(other.Id, 0, default));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_ref_written_into_a_column_is_refused_with_a_reason(Provider p)
    {
        await using var shop = Shop(p);
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("x10.ref_in_column", new { }), Priya, InitiatorKind.Human));
        Assert.Contains("Ref is for effects", ex.Message);
    }

    [Fact]
    public async Task Outside_a_run_Ref_needs_a_saved_row()
    {
        await using var shop = new Shop(true);
        using var scope = shop.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        var outbox = scope.ServiceProvider.GetRequiredService<IVetoableOutbox>();
        var refund = new Refund { OrderId = 1048, Amount = 1m, Reason = "ui" };
        db.Refunds.Add(refund);
        Assert.Throws<InvalidOperationException>(() => outbox.Ref(refund));
        await db.SaveChangesAsync();
        Assert.Equal(refund.Id.ToString(), outbox.Ref(refund));
        Assert.Equal("1048", outbox.Ref(db.Orders.Single(o => o.Id == 1048)));
    }
}
