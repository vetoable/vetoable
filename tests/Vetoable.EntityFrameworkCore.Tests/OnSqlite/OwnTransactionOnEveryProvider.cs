// The SQLite cases of tests/Vetoable.Matrix.Tests/OwnTransactionOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>When the app opens its transaction: always, or only at apply (the code behaves differently there).</summary>
public sealed class OpenTransaction { public bool Always; public bool AtApply; }

/// <summary>eShop's price change: the app's own service saves through ResilientTransaction (BeginTransaction).</summary>
public sealed class PricesWithTransactions(CatalogDb db, OpenTransaction open, VetoableExecutionContext exec)
{
    [AgentAction("price.change_resilient")]
    public async Task ChangePrice(int id, decimal price)
    {
        if (open.Always || open.AtApply && exec.Mode == ExecutionMode.Apply)
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            (await db.Items.FindAsync(id))!.Price = price;
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return;
        }
        (await db.Items.FindAsync(id))!.Price = price;
        await db.SaveChangesAsync();
    }

    /// <summary>The pattern that works in and outside Vetoable: open one only when there is none.</summary>
    [AgentAction("price.change_guarded")]
    public async Task ChangePriceGuarded(int id, decimal price)
    {
        await using var own = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync() : null;
        (await db.Items.FindAsync(id))!.Price = price;
        await db.SaveChangesAsync();
        if (own is not null) await own.CommitAsync();
    }
}

/// <summary>ADR 0019 §5: the app's own transaction inside a run is refused with what to change, on every provider.</summary>
[Collection("sqlite-db")]
public class OwnTransactionOnEveryProvider(Databases dbs)
{
    private async Task<ServiceProvider> Start(Provider p, OpenTransaction open)
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        s.AddDbContext<CatalogDb>(o => use(o));
        s.AddSingleton(open);
        s.AddScoped<PricesWithTransactions>();
        s.AddVetoable<CatalogDb>(v => v.AddActions<PricesWithTransactions>());
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDb>();
        await db.Database.EnsureCreatedAsync();
        db.Items.Add(new CatalogItem { Id = 1, Name = "Adventurer GPS Watch", Price = 109.99m });
        await db.SaveChangesAsync();
        return sp;
    }

    private static async Task<decimal> Price(IServiceProvider sp)
    {
        using var scope = sp.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<CatalogDb>().Items.AsNoTracking().SingleAsync()).Price;
    }

    private const string Says = "price.change_resilient opens its own transaction (BeginTransaction). Vetoable's run owns the transaction: remove it from the action's path or open one only when Database.CurrentTransaction == null. Send messages after commit through the outbox.";

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_draft_that_opens_its_own_transaction_is_refused_with_what_to_change(Provider p)
    {
        await using var sp = await Start(p, new OpenTransaction { Always = true });
        var registry = sp.GetRequiredService<ActionRegistry>();
        var ex = await Assert.ThrowsAsync<VetoablePeopleOnlyException>(() => sp.GetRequiredService<ChangeSetService>().ProposeAsync(
            registry.Call("price.change_resilient", new { id = 1, price = 115m }), Principal.Human("sam"), InitiatorKind.Human));
        Assert.Equal(Says, ex.Message);
        Assert.Equal(109.99m, await Price(sp));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task At_apply_the_change_fails_with_the_same_reason_and_writes_nothing(Provider p)
    {
        var open = new OpenTransaction();
        await using var sp = await Start(p, open);
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var cs = await vetoable.ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call("price.change_resilient", new { id = 1, price = 115m }),
            Principal.Human("sam"), InitiatorKind.Human);
        open.AtApply = true;
        var done = await vetoable.ApproveAsync(cs.Id, Principal.Human("priya")); // the last approval applies
        Assert.Equal((ChangeSetStatus.Failed, Says), (done.Status, done.StatusReason));
        Assert.Equal(109.99m, await Price(sp));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Opening_one_only_when_there_is_none_works_in_a_run_and_outside(Provider p)
    {
        await using var sp = await Start(p, new OpenTransaction());
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var cs = await vetoable.ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call("price.change_guarded", new { id = 1, price = 115m }),
            Principal.Human("sam"), InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await vetoable.ApproveAsync(cs.Id, Principal.Human("priya"))).Status);
        Assert.Equal(115m, await Price(sp));
        using (var scope = sp.CreateScope()) await scope.ServiceProvider.GetRequiredService<PricesWithTransactions>().ChangePriceGuarded(1, 120m); // the app alone
        Assert.Equal(120m, await Price(sp));
    }
}
