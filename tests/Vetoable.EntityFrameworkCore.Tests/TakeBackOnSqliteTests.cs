using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

public sealed class SqliteUndoActions(ShopDb db)
{
    [AgentAction("su.add_refund")]
    public async Task AddRefund(int orderId, decimal amount, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Refunded += amount;
        db.Refunds.Add(new Refund { OrderId = orderId, Amount = amount, Reason = "quiet" });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("su.delete_order")]
    public async Task DeleteOrder(int orderId, CancellationToken ct)
    {
        db.Orders.Remove(await db.Orders.SingleAsync(o => o.Id == orderId, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("su.delete_refund")]
    public async Task DeleteRefund(int refundId, CancellationToken ct)
    {
        db.Refunds.Remove(await db.Refunds.SingleAsync(r => r.Id == refundId, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("su.freeze", Undo = "su.unfreeze")]
    public async Task Freeze(int orderId, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "Frozen";
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("su.unfreeze")]
    public async Task Unfreeze(int orderId, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "Delivered (unfrozen)";
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// ADR 0009 on SQLite: the built-in revert writes every row back to what it was, newest first, and never over a later change;
/// what it cannot take back it refuses with the reason. (The same on PostgreSQL and SQL Server is in the matrix.)
/// </summary>
public class TakeBackOnSqliteTests
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus");

    private static Shop NewShop() => new(true, extra: s => s.AddScoped<SqliteUndoActions>(), configureVetoable: v => v.AddActions<SqliteUndoActions>());

    private static async Task<ChangeSet> Apply(Shop shop, string action, object args)
    {
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call(action, args), Jordan, InitiatorKind.Human);
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        if (done.Status == ChangeSetStatus.Pending) done = await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        return done;
    }

    private static async Task<ChangeSet> TakeBack(Shop shop, ChangeSet original)
    {
        var revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya);
        var done = await shop.Vetoable.ApproveAsync(revert.Id, Marcus);
        if (done.Status == ChangeSetStatus.Pending) done = await shop.Vetoable.ApproveAsync(revert.Id, Principal.Human("sam"));
        return done;
    }

    private static ChangeSetStatus StatusOf(Shop shop, Guid id) => shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default).Result!.Status;

    private static Task<string> Refused(Shop shop, ChangeSet original) =>
        Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeRevertAsync(original.Id, Priya)).ContinueWith(t => t.Result.Message);

    [Fact]
    public async Task A_field_edit_goes_back_and_its_original_is_marked_taken_back()
    {
        await using var shop = NewShop();
        var original = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Status = "Lost", Region = "QC" } });
        var revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya);
        Assert.Equal([("Region", "QC", "ON"), ("Status", "Lost", "Delivered")], revert.Diff.Changes.Single().Fields.Select(f => (f.Field, f.Before, f.After)).Order());
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(revert.Id, Marcus)).Status);
        Assert.Equal(("Delivered", "ON"), shop.Query(db => db.Orders.Where(o => o.Id == 1048).Select(o => new { o.Status, o.Region }).AsEnumerable().Select(o => (o.Status, o.Region)).Single()));
        Assert.Equal(ChangeSetStatus.Reverted, StatusOf(shop, original.Id));
    }

    [Fact]
    public async Task A_new_row_is_deleted_and_a_converted_value_goes_back()
    {
        await using var shop = NewShop();
        var original = await Apply(shop, "su.add_refund", new { orderId = 1049, amount = 7.5m });
        var revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya);
        Assert.Equal([("Order", ChangeKind.Modified), ("Refund", ChangeKind.Deleted)], revert.Diff.Changes.Select(c => (c.Entity, c.Kind)).Order());
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(revert.Id, Marcus)).Status);
        Assert.Equal(0, shop.Query(db => db.Refunds.Count()));
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1049).Refunded));
    }

    [Fact]
    public async Task A_deleted_row_with_a_key_the_app_chose_comes_back_with_every_column()
    {
        await using var shop = NewShop();
        var before = shop.Query(db => db.Orders.AsNoTracking().Single(o => o.Id == 1049));
        var original = await Apply(shop, "su.delete_order", new { orderId = 1049 });
        Assert.Equal(ChangeSetStatus.Applied, (await TakeBack(shop, original)).Status);
        var after = shop.Query(db => db.Orders.AsNoTracking().Single(o => o.Id == 1049));
        Assert.Equal((before.Customer, before.Region, before.Paid, before.Refunded, before.InternalNote, before.Status),
            (after.Customer, after.Region, after.Paid, after.Refunded, after.InternalNote, after.Status));
    }

    [Fact]
    public async Task A_deleted_row_that_exists_again_or_had_a_generated_key_is_left_to_people()
    {
        await using var shop = NewShop();
        var order = await Apply(shop, "su.delete_order", new { orderId = 1049 });
        shop.Query(db => { db.Orders.Add(new Order { Id = 1049, Customer = "New" }); return db.SaveChanges(); });
        Assert.Equal("Order 1049 exists again; take it back by hand.", await Refused(shop, order));

        await Apply(shop, "su.add_refund", new { orderId = 1048, amount = 1m });
        var refund = await Apply(shop, "su.delete_refund", new { refundId = shop.Query(db => db.Refunds.Single().Id) });
        Assert.Contains("whose number the database gives out", await Refused(shop, refund)); // the planner says so before the take-back is made
    }

    [Fact]
    public async Task A_row_changed_or_gone_since_is_never_overwritten()
    {
        await using var shop = NewShop();
        var edit = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Status = "Lost" } });
        shop.Query(db => { db.Orders.Single(o => o.Id == 1048).Status = "Found"; return db.SaveChanges(); });
        Assert.Equal("Order 1048.Status was changed since; take it back by hand.", await Refused(shop, edit));
        Assert.Equal("Found", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));

        var added = await Apply(shop, "su.add_refund", new { orderId = 1049, amount = 2m });
        shop.Query(db => { db.Refunds.Single().Reason = "edited"; return db.SaveChanges(); });
        Assert.EndsWith(".Reason was changed since; take it back by hand.", await Refused(shop, added));
        shop.Query(db => { db.Refunds.Remove(db.Refunds.Single()); return db.SaveChanges(); });
        Assert.EndsWith("no longer exists; take it back by hand.", await Refused(shop, added));
    }

    [Fact]
    public async Task Binary_data_is_left_to_people()
    {
        await using var shop = NewShop();
        shop.Query(db => { db.Attachments.Add(new Attachment { Id = 5, Data = [1, 2] }); return db.SaveChanges(); });
        var replaced = await Apply(shop, "attachments.replace", new { id = 5, base64 = Convert.ToBase64String([3, 4]) });
        Assert.Equal("Attachment.Data cannot be taken back automatically (ADR 0009 §3).", await Refused(shop, replaced));
    }

    [Fact]
    public async Task A_declared_undo_runs_with_the_original_arguments()
    {
        await using var shop = NewShop();
        var original = await Apply(shop, "su.freeze", new { orderId = 1048 });
        var done = await TakeBack(shop, original);
        Assert.Equal(("su.unfreeze", original.Action.ArgumentsJson), (done.Action.ActionName, done.Action.ArgumentsJson));
        Assert.Equal("Delivered (unfrozen)", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        Assert.Equal(ChangeSetStatus.Reverted, StatusOf(shop, original.Id));
    }

    [Fact]
    public async Task Taking_back_the_take_back_puts_the_first_change_in_force_again()
    {
        await using var shop = NewShop();
        var original = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Region = "QC" } });
        var revert = await TakeBack(shop, original);
        Assert.Equal(ChangeSetStatus.Applied, (await TakeBack(shop, revert)).Status);
        Assert.Equal("QC", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Region));
        Assert.Equal((ChangeSetStatus.Reverted, ChangeSetStatus.Applied), (StatusOf(shop, revert.Id), StatusOf(shop, original.Id)));
    }

    [Fact]
    public async Task A_take_back_of_a_take_back_is_followed_thirty_two_levels_and_then_refused_in_words()
    {
        await using var shop = NewShop();
        var last = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Status = "Lost" } });
        for (var level = 1; level < ChangeSetService.MaxTakeBackDepth; level++) // each one takes back the one before: Lost, Delivered, Lost, ...
        {
            var back = await shop.Vetoable.ProposeRevertAsync(last.Id, Priya);
            Assert.True(await shop.Vetoable.MayApproveAsync(Marcus, back)); // the right is still followed to the first original
            last = await shop.Vetoable.ApproveAsync(back.Id, Marcus);
            Assert.Equal(ChangeSetStatus.Applied, last.Status);
        }
        var refused = await Assert.ThrowsAsync<VetoableException>(() => shop.Vetoable.ProposeRevertAsync(last.Id, Priya));
        Assert.IsNotType<VetoableForbiddenException>(refused); // not "you may not": the chain is too long, said so
        Assert.Contains("taken back and restored 31 times over", refused.Message);
    }
}
