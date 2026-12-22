using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>
/// While armed, another connection changes order 1049 right before the apply's UPDATE of that order runs - after Vetoable read
/// the before-image. Only the apply's isolation level can stop this lost update.
/// </summary>
public sealed class RacingClerk(Func<DbConnection> open) : DbCommandInterceptor
{
    public bool Armed;
    public bool ClerkCommitted;

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default)
    {
        if (Armed && e.CommandSource == CommandSource.SaveChanges && command.CommandText.Contains("UPDATE") && command.CommandText.Contains("Orders"))
        {
            Armed = false;
            await Clerk(ct);
        }
        return r;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default)
    {
        if (Armed && e.CommandSource == CommandSource.SaveChanges && command.CommandText.Contains("UPDATE") && command.CommandText.Contains("Orders"))
        {
            Armed = false;
            await Clerk(ct);
        }
        return r;
    }

    /// <summary>A real other user: its own flow, which does not carry the run (the guard rightly refuses writes from the run's flow).</summary>
    private Task Clerk(CancellationToken ct)
    {
        using (ExecutionContext.SuppressFlow()) return Task.Run(() => ClerkWrite(ct));
    }

    private async Task ClerkWrite(CancellationToken ct)
    {
        try
        {
            await using var conn = open();
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE \"Orders\" SET \"Refunded\" = 99 WHERE \"Id\" = 1049";
            cmd.CommandTimeout = 2;
            await cmd.ExecuteNonQueryAsync(ct);
            ClerkCommitted = true;
        }
        catch (Exception) { ClerkCommitted = false; } // blocked by the apply's locks: nothing lost
    }
}

/// <summary>ADR 0004 §3-§4: the database confirms what was written (A10, A17 on PG and SQLite) and apply loses no update (A22).</summary>
[Collection("db")]
public class FactCheckOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    public static TheoryData<Provider> WithFactCheck => new() { Provider.Sqlite, Provider.Postgres };

    private static void Sql(Shop shop, string sql) => shop.Query(db => db.Database.ExecuteSqlRaw(sql));

    /// <summary>The app has started (catalog checked, canary passed); later a DBA changes the database.</summary>
    private static Task Started(Shop shop) =>
        shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "warm", role = "up" }), Jordan, InitiatorKind.Human);

    [Theory, MemberData(nameof(WithFactCheck))]
    public async Task Rows_a_trigger_writes_are_caught_A10(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        await Started(shop);
        if (p == Provider.Postgres)
        {
            Sql(shop, "CREATE FUNCTION touch_rates() RETURNS trigger AS $$ BEGIN UPDATE \"TaxRates\" SET \"Rate\" = \"Rate\"; RETURN NEW; END $$ LANGUAGE plpgsql");
            Sql(shop, "CREATE TRIGGER t AFTER UPDATE ON \"Orders\" FOR EACH ROW EXECUTE FUNCTION touch_rates()");
        }
        else Sql(shop, "CREATE TRIGGER t AFTER UPDATE ON \"Orders\" BEGIN UPDATE \"TaxRates\" SET \"Rate\" = \"Rate\"; END");

        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human));
        Assert.Contains("not shown", ex.Message);
    }

    [Theory, MemberData(nameof(WithFactCheck))]
    public async Task Cascade_the_model_does_not_know_is_caught_A17(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        await Started(shop);
        Sql(shop, "CREATE TABLE \"Notes\" (\"Id\" int PRIMARY KEY, \"OrderId\" int REFERENCES \"Orders\"(\"Id\") ON DELETE CASCADE)");
        Sql(shop, "INSERT INTO \"Notes\" VALUES (1, 1049)");

        await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.delete_stub", new { orderId = 1049 }), Jordan, InitiatorKind.Human));
        Assert.Equal(1, shop.Query(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM \"Notes\"").Single()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Apply_never_overwrites_a_concurrent_write_A22(Provider p)
    {
        var use = dbs.Fresh(p);
        var clerk = new RacingClerk(Databases.OtherConnection(use));
        await using var shop = new Shop(autoApply: false, useDatabase: use, interceptor: clerk);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 30m, reason = "late" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);

        clerk.Armed = true;
        ChangeSet? result = null;
        try { result = await shop.Vetoable.ApplyAsync(cs.Id); }
        catch (VetoableTransientException) { }

        var refunded = shop.Query(db => db.Orders.Single(o => o.Id == 1049).Refunded);
        var status = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default))!.Status;
        if (clerk.ClerkCommitted)
        {
            Assert.Equal(ChangeSetStatus.Approved, status); // not overwritten, and retryable: a transient conflict, not a failure
            Assert.Equal(99m, refunded);
        }
        else
        {
            Assert.Equal(ChangeSetStatus.Applied, result!.Status);
            Assert.Equal(30m, refunded);
        }
    }
}
