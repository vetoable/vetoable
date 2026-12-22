using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>Actions that try to take the run's transaction into their own hands (final review F1).</summary>
public sealed class TransactionTricks(ShopDb db)
{
    private async Task Touch(CancellationToken ct) { (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "Touched"; await db.SaveChangesAsync(ct); }

    [AgentAction("tx.commit")]
    public async Task Commit(CancellationToken ct) { await Touch(ct); await db.Database.CommitTransactionAsync(ct); }

    [AgentAction("tx.rollback")]
    public async Task Rollback(CancellationToken ct) { await Touch(ct); await db.Database.RollbackTransactionAsync(ct); }

    [AgentAction("tx.savepoint")]
    public async Task Savepoint(CancellationToken ct) { await Touch(ct); await db.Database.CurrentTransaction!.CreateSavepointAsync("mine", ct); }

    [AgentAction("tx.dispose")]
    public async Task Dispose(CancellationToken ct) { await Touch(ct); await db.Database.CurrentTransaction!.DisposeAsync(); await Touch(ct); }

    [AgentAction("tx.own")]
    public async Task Own(CancellationToken ct)
    {
        await using var own = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(ct) : null;
        await Touch(ct);
        if (own is not null) await own.CommitAsync(ct);
    }

    [AgentAction("tx.sql")]
    public Task Sql(CancellationToken ct) => db.Database.ExecuteSqlRawAsync("UPDATE Orders SET Status = 'X'", ct);

    [AgentAction("tx.bulk")]
    public Task Bulk(CancellationToken ct) => db.Orders.Where(o => o.Id == 1048).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "X"), ct);
}

/// <summary>
/// ADR 0004 §3 on SQLite: the run owns its transaction. An action that commits, rolls back, makes a savepoint or disposes it, or
/// sends SQL or a bulk statement past SaveChanges, is refused before it reaches the database, with a reason people can act on.
/// </summary>
public class TransactionGuardTests
{
    private static Shop NewShop() => new(extra: s => s.AddScoped<TransactionTricks>(), configureVetoable: v => v.AddActions<TransactionTricks>());

    private static async Task<string> Refusal(Shop shop, string action)
    {
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call(action, new { }), Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        return ex.Message;
    }

    private const string Rule = " Actions may change data only through their DbContext and SaveChanges.";

    [Theory]
    [InlineData("tx.commit")]
    [InlineData("tx.rollback")]
    public async Task Committing_or_rolling_back_is_refused(string action)
    {
        await using var shop = NewShop();
        Assert.Equal($"{action} tried to use the database to control its transaction (commit, rollback or a new transaction)." + Rule, await Refusal(shop, action));
    }

    [Fact]
    public async Task A_savepoint_outside_save_changes_is_refused()
    {
        await using var shop = NewShop();
        Assert.Equal("tx.savepoint tried to use the database to control savepoints of its transaction." + Rule, await Refusal(shop, "tx.savepoint"));
    }

    [Fact]
    public async Task Disposing_the_transaction_is_refused()
    {
        await using var shop = NewShop();
        Assert.Equal("tx.dispose tried to use the database to dispose its transaction." + Rule, await Refusal(shop, "tx.dispose"));
    }

    [Fact]
    public async Task An_action_that_opens_a_transaction_only_when_there_is_none_works_in_a_run()
    {
        await using var shop = NewShop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("tx.own", new { }), Principal.Human("jordan"), InitiatorKind.Human);
        Assert.Equal(("Order", "1048", "Touched"), (cs.Diff.Changes.Single().Entity, cs.Diff.Changes.Single().Key, cs.Diff.Changes.Single().Fields.Single().After));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"))).Status);
        Assert.Equal("Touched", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }

    [Theory]
    [InlineData("tx.sql", "ExecuteSqlRaw")]
    [InlineData("tx.bulk", "BulkUpdate")]
    public async Task Sql_and_bulk_statements_are_refused_and_named(string action, string source)
    {
        await using var shop = NewShop();
        Assert.Equal($"{action} tried to use the database with {source}; bulk operations, raw SQL and FromSql are not supported in actions." + Rule, await Refusal(shop, action));
    }

    [Fact]
    public async Task Outside_a_run_the_app_uses_its_database_as_it_likes()
    {
        await using var shop = NewShop();
        using var scope = shop.Services.CreateScope();
        var tricks = scope.ServiceProvider.GetRequiredService<TransactionTricks>();
        await tricks.Own(default);
        await tricks.Sql(default);
        Assert.Equal("X", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }
}
