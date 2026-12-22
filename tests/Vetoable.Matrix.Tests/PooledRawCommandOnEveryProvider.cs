using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>
/// ADR 0018 §10: a raw command on another, already pooled connection during an EF command of the run (a user's interceptor)
/// is refused before it is sent - matched to the run's executing connection, not to a slot. SQLite has no provider command
/// events: its guard is the fact check (written limit).
/// </summary>
[Collection("db")]
public class PooledRawCommandOnEveryProvider(Databases dbs)
{
    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task An_interceptors_command_on_a_pooled_connection_is_refused_and_writes_nothing(Provider p)
    {
        var use = dbs.Fresh(p);
        var open = Databases.OtherConnection(use);
        var spy = new AuditingInterceptor(open);
        await using var shop = new Shop(useDatabase: use, interceptor: spy);
        await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default); // tables and canary
        await using (var warm = open()) { await warm.OpenAsync(); } // an idle pooled connection the interceptor will get without connecting
        spy.Armed = true;
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }),
            Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Contains("outside EF", ex.Message); // refused in the run, not by the startup canary
        Assert.False(spy.Written);
        Assert.Equal(1, shop.Query(db => db.TaxRates.Count()));
    }

    [Fact]
    public async Task A_provider_that_cannot_say_which_connection_executes_stops_the_app()
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(Provider.Postgres));
        Vetoable.EntityFrameworkCore.RunGuard.BlindForTests = true;
        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }),
                Principal.Human("jordan"), InitiatorKind.Human));
            Assert.Contains("during an EF command was not refused", ex.Message);
        }
        finally { Vetoable.EntityFrameworkCore.RunGuard.BlindForTests = false; }
    }
}

/// <summary>ADR 0018 §10: a race that took EF's slot is detected when EF's own command finds it taken.</summary>
[Collection("db")]
public class SlotRaceOnPostgres(Databases dbs)
{
    [Fact]
    public async Task Efs_own_command_finding_its_slot_taken_fails_the_run_and_degrades_the_health()
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(Provider.Postgres));
        await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default);
        var health = shop.Services.GetRequiredService<Vetoable.VetoableHealth>();
        Vetoable.EntityFrameworkCore.NetGuard.EnsureListening(health);
        Vetoable.EntityFrameworkCore.RunGuard.EnsureSubscribed();
        using var scope = shop.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        await db.Database.OpenConnectionAsync();
        var run = new Vetoable.EntityFrameworkCore.VetoableRun(db, "x18.race") { HasTransaction = true };
        Exception? refused;
        using (Vetoable.EntityFrameworkCore.VetoableRun.Enter(run))
        {
            Vetoable.EntityFrameworkCore.VetoableRun.Sending = run; // EF is sending a command of this run on this flow...
            Interlocked.Exchange(ref run.ProviderSlot, 0);          // ...whose slot another command already took
            refused = Record.Exception(() =>
            {
                using var c = db.Database.GetDbConnection().CreateCommand(); // the run's connection, executing: EF's own command
                c.CommandText = "SELECT 1";
                c.ExecuteScalar();
            });
            Vetoable.EntityFrameworkCore.VetoableRun.Sending = null;
        }
        run.Phase = Vetoable.EntityFrameworkCore.RunPhase.Closed;
        Assert.Contains("a command on another connection ran during this EF command and may have written outside the run", refused?.Message ?? refused?.InnerException?.Message ?? "");
        Assert.True(health.Degraded);
        Assert.Contains(health.Warnings, w => w.Contains("x18.race"));
    }
}
