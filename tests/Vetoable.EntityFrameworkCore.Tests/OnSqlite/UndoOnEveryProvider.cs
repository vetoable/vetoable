// The SQLite cases of tests/Vetoable.Matrix.Tests/UndoOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

public sealed class UndoActions(ShopDb db)
{
    [AgentAction("u.add_refund_quietly")]
    [RequiresApproval(2)]
    public async Task AddRefundQuietly(int orderId, decimal amount, CancellationToken ct)
    {
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        order.Refunded += amount;
        db.Refunds.Add(new Refund { OrderId = orderId, Amount = amount, Reason = "quiet" });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("u.delete_order")]
    public async Task DeleteOrder(int orderId, CancellationToken ct)
    {
        db.Orders.Remove(await db.Orders.SingleAsync(o => o.Id == orderId, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("u.delete_refund")]
    public async Task DeleteRefund(int refundId, CancellationToken ct)
    {
        db.Refunds.Remove(await db.Refunds.SingleAsync(r => r.Id == refundId, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("u.freeze", Undo = "u.unfreeze")]
    public async Task Freeze(int orderId, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "Frozen";
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("u.unfreeze")]
    public async Task Unfreeze(int orderId, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "Delivered (unfrozen)";
        await db.SaveChangesAsync(ct);
    }
}

public sealed class BadUndo
{
    [AgentAction("bad.x", Undo = "bad.missing")]
    public Task X(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Sprint 3, E8 (ADR 0009): undo is a new ChangeSet, approved like any change, never overwriting a later change.</summary>
[Collection("sqlite-db")]
public class UndoOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private Shop Shop(Provider p) =>
        new(true, useDatabase: dbs.Fresh(p), extra: s => s.AddScoped<UndoActions>(), configureVetoable: v => v.AddActions<UndoActions>());

    private static async Task<ChangeSet> Apply(Shop shop, string action, object args)
    {
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call(action, args), Jordan, InitiatorKind.Human);
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        if (done.Status != ChangeSetStatus.Applied) done = await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        return done;
    }

    private static async Task<ChangeSet> Revert(Shop shop, ChangeSet original)
    {
        var revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya);
        Assert.Equal(original.Id, revert.RevertOf);
        Assert.True(revert.RequiredApprovals >= original.RequiredApprovals);
        var done = await shop.Vetoable.ApproveAsync(revert.Id, Marcus);
        if (done.Status == ChangeSetStatus.Pending) done = await shop.Vetoable.ApproveAsync(revert.Id, Principal.Human("sam"));
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        return done;
    }

    private static ChangeSetStatus StatusOf(Shop shop, Guid id) =>
        shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default).GetAwaiter().GetResult()!.Status;

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_field_edit_is_taken_back_and_the_original_is_reverted_in_the_same_write(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Status = "Lost" } });
        var revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya);
        var field = revert.Diff.Changes.Single().Fields.Single(f => f.Field == "Status");
        Assert.Equal(("Lost", "Delivered"), (field.Before, field.After)); // approvers see exactly what the revert writes
        var done = await shop.Vetoable.ApproveAsync(revert.Id, Marcus);

        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        Assert.Equal(ChangeSetStatus.Reverted, StatusOf(shop, original.Id));
        Assert.Equal(1, shop.Query(db => db.Set<AuditRow>().Count(a => a.ChangeSetId == original.Id && a.Event == "Reverted")));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_new_row_is_deleted_and_converted_fields_go_back(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, "u.add_refund_quietly", new { orderId = 1049, amount = 7.5m });
        var done = await Revert(shop, original);
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        Assert.Equal(0, shop.Query(db => db.Refunds.Count()));
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1049).Refunded)); // decimal stored as double: converter both ways
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_deleted_row_with_a_client_key_comes_back_with_every_column(Provider p)
    {
        await using var shop = Shop(p);
        var before = shop.Query(db => db.Orders.AsNoTracking().Single(o => o.Id == 1049));
        var original = await Apply(shop, "u.delete_order", new { orderId = 1049 });
        Assert.Equal(ChangeSetStatus.Applied, (await Revert(shop, original)).Status);
        var after = shop.Query(db => db.Orders.AsNoTracking().Single(o => o.Id == 1049));
        Assert.Equal((before.Customer, before.Region, before.Paid, before.InternalNote, before.Status), (after.Customer, after.Region, after.Paid, after.InternalNote, after.Status));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_row_changed_since_is_never_overwritten(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Status = "Lost" } });
        shop.Query(db => { db.Orders.Single(o => o.Id == 1048).Status = "Found"; return db.SaveChanges(); });
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeRevertAsync(original.Id, Priya));
        Assert.Contains("changed since", ex.Message);
        Assert.Equal("Found", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_change_made_after_approval_of_the_revert_makes_it_stale(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Status = "Lost" } });
        var revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya);
        shop.Query(db => { db.Orders.Single(o => o.Id == 1048).Status = "Found"; return db.SaveChanges(); });
        var done = await shop.Vetoable.ApproveAsync(revert.Id, Marcus);
        Assert.NotEqual(ChangeSetStatus.Applied, done.Status);
        Assert.Equal("Found", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        Assert.Equal(ChangeSetStatus.Applied, StatusOf(shop, original.Id));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_declared_compensation_runs_with_the_original_arguments(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, "u.freeze", new { orderId = 1048 });
        var done = await Revert(shop, original);
        var revert = shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(done.Id, default).GetAwaiter().GetResult()!;
        Assert.Equal("u.unfreeze", revert.Action.ActionName);
        Assert.Equal(original.Action.ArgumentsJson, revert.Action.ArgumentsJson);
        Assert.Equal("Delivered (unfrozen)", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        Assert.Equal(ChangeSetStatus.Reverted, StatusOf(shop, original.Id));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Two_reverts_of_one_change_only_one_applies(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Region = "QC" } });
        var first = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya);
        var second = await shop.Vetoable.ProposeRevertAsync(original.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(first.Id, Marcus)).Status);
        var late = await shop.Vetoable.ApproveAsync(second.Id, Priya);
        Assert.NotEqual(ChangeSetStatus.Applied, late.Status);
        Assert.Equal("ON", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Region));
        Assert.Equal(ChangeSetStatus.Reverted, StatusOf(shop, original.Id));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_revert_can_itself_be_taken_back(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Region = "QC" } });
        var revert = await Revert(shop, original);
        var again = await Revert(shop, revert);
        Assert.Equal(ChangeSetStatus.Applied, again.Status);
        Assert.Equal("QC", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Region));
        Assert.Equal(ChangeSetStatus.Reverted, StatusOf(shop, revert.Id));
        Assert.Equal(ChangeSetStatus.Applied, StatusOf(shop, original.Id)); // in force again (retro S3-8)
        Assert.Equal(1, shop.Query(db => db.Set<AuditRow>().Count(a => a.ChangeSetId == original.Id && a.Event == "Reinstated")));
    }

    [Fact]
    public async Task What_cannot_be_taken_back_is_refused_with_the_reason()
    {
        await using var shop = new Shop(true, extra: s => s.AddScoped<UndoActions>(), configureVetoable: v => v.AddActions<UndoActions>());
        // Sent messages: a database revert cannot unsend them.
        var refund = await Apply(shop, "refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" });
        Assert.Contains("can't be taken back automatically", (await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeRevertAsync(refund.Id, Priya))).Message);
        // A deleted row with a database-generated key.
        var deleted = await Apply(shop, "u.delete_refund", new { refundId = shop.Query(db => db.Refunds.Single().Id) });
        Assert.Contains("whose number the database gives out", (await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeRevertAsync(deleted.Id, Priya))).Message); // said by the planner, before anything runs
        // Only applied changes.
        var pending = await shop.Vetoable.ProposeAsync(shop.Actions.Call("u.freeze", new { orderId = 1048 }), Jordan, InitiatorKind.Human);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => shop.Vetoable.ProposeRevertAsync(pending.Id, Priya));
    }

    [Fact]
    public async Task Only_people_who_may_approve_take_a_change_back_and_never_through_propose()
    {
        await using var shop = new Shop(true, extra: s => s.AddScoped<UndoActions>(), configureVetoable: v => v.AddActions<UndoActions>());
        var original = await Apply(shop, "u.freeze", new { orderId = 1048 });
        Assert.Contains("Only people", (await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeRevertAsync(original.Id, Principal.Agent("agent:mcp")))).Message);
        Assert.Contains("Only people", (await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeRevertAsync(original.Id, Jordan.Via(Principal.Agent("agent:mcp"))))).Message);
        shop.Auth.NoApprove.Add("jordan"); // she may propose, but taking back needs someone who may approve
        Assert.Contains("may not take back", (await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeRevertAsync(original.Id, Jordan))).Message);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(
            shop.Actions.Call(BuiltInActionNames.Revert, new { changeSetId = original.Id }), Jordan, InitiatorKind.Human));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(
            shop.Actions.Call("u.unfreeze", new { orderId = 1048 }), Jordan, InitiatorKind.Human, revertOf: original.Id));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_right_to_take_back_is_read_again_at_apply(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Status = "Lost" } });
        var revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya);
        shop.Auth.NoApprove.Add("priya"); // he lost the right over the original before the revert was applied (R8)
        var done = await shop.Vetoable.ApproveAsync(revert.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Failed, done.Status);
        Assert.Equal("Lost", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        Assert.Equal(ChangeSetStatus.Applied, StatusOf(shop, original.Id));
    }

    [Fact]
    public void An_undo_that_names_no_action_is_found_at_startup() =>
        Assert.Contains("bad.missing", Assert.Throws<InvalidOperationException>(() => new ActionRegistry([typeof(BadUndo)])).Message);
}
