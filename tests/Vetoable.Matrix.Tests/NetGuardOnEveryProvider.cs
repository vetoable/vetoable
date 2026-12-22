using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

public sealed class RawConnectionActions(ShopDb db)
{
    /// <summary>A fresh raw connection to the run's own database, as Dapper code would open it.</summary>
    [AgentAction("x18.raw_open")]
    public async Task RawOpen(CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == 1049, ct)).Status = "Held";
        await db.SaveChangesAsync(ct);
        var unpooled = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = db.Database.GetConnectionString() };
        unpooled["Pooling"] = false;
        await using var conn = db.Database.GetDbConnection().GetType().GetConstructor(Type.EmptyTypes)!.Invoke(null) as System.Data.Common.DbConnection;
        conn!.ConnectionString = unpooled.ConnectionString;
        await conn.OpenAsync(ct);
    }
}

/// <summary>ADR 0018 §3 on real drivers: only the run's own DbContext opening may connect; a raw connection to the same database may not.</summary>
[Collection("db")]
public class NetGuardOnEveryProvider(Databases dbs)
{
    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)] // SQLite opens no socket: its guard is the command's
    public async Task A_raw_connection_to_the_same_database_is_refused_before_it_connects(Provider p)
    {
        await using var shop = new Shop(true, useDatabase: dbs.Fresh(p), extra: s => s.AddScoped<RawConnectionActions>(), configureVetoable: v => v.AddActions<RawConnectionActions>());
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("x18.raw_open", new { }), Principal.Human("priya"), InitiatorKind.Human)
            .WaitAsync(TimeSpan.FromSeconds(20)));
        // SQL Server: refused at its connect (the network guard); Npgsql reports opening a connection as a provider activity, which the
        // command guard refuses even earlier. Either way nothing connected and nothing was written.
        Assert.True(ex.Message.Contains("tried to reach") || ex.Message.Contains("outside EF"), ex.Message);
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1049).Status));
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task The_runs_own_context_may_open_a_new_connection_and_another_context_may_not(Provider p)
    {
        var use = dbs.Fresh(p);
        await using var shop = new Shop(true, useDatabase: use);
        await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default); // the canary has run
        NetGuard.EnsureListening(null);
        RunGuard.EnsureSubscribed(); // as the runner does before every run
        Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
        Npgsql.NpgsqlConnection.ClearAllPools(); // whatever EF opens next is a new physical connection
        using var scope = shop.Services.CreateScope();
        var own = scope.ServiceProvider.GetRequiredService<ShopDb>();
        using var otherScope = shop.Services.CreateScope();
        var other = otherScope.ServiceProvider.GetRequiredService<ShopDb>();
        var run = new VetoableRun(own, "x18.window");
        Task opened, foreign;
        using (VetoableRun.Enter(run))
        {
            opened = Task.Run(() => own.Database.OpenConnectionAsync());   // the run's own: inside its window
            await opened.WaitAsync(TimeSpan.FromSeconds(20));
            foreign = Task.Run(() => other.Database.OpenConnectionAsync()); // another context to the same database
        }
        // SQL Server: parked at its connect by the network guard. Npgsql reports opening as an activity, refused by the command guard
        // before its socket. Either way it never connects.
        await Task.WhenAny(run.NetworkRefused.Task, foreign).WaitAsync(TimeSpan.FromSeconds(20));
        if (run.NetworkRefused.Task.IsCompleted) { Assert.Contains("tried to reach", await run.NetworkRefused.Task); Assert.False(foreign.IsCompleted); }
        else Assert.IsAssignableFrom<VetoableException>((await Assert.ThrowsAnyAsync<Exception>(() => foreign)) is var ex && ex is VetoableException ? ex : ex.InnerException);
        run.Phase = RunPhase.Closed;
        await own.Database.CloseConnectionAsync();
    }
}
