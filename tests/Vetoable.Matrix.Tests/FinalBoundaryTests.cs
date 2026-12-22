using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>Final review break actions: each tries to write past the run in a way the guards do not model.</summary>
public sealed class BoundaryBreakService(ShopDb db, IServiceProvider services)
{
    private DbConnection Other() => services.GetRequiredService<Func<DbConnection>>()();

    private async Task Touch(CancellationToken ct) { (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "Touched"; await db.SaveChangesAsync(ct); }

    private static async Task Exec(DbConnection conn, string sql, CancellationToken ct = default)
    {
        await using var c = conn.CreateCommand();
        c.CommandText = sql;
        await c.ExecuteNonQueryAsync(ct);
    }

    /// <summary>F1: the action commits the run's own transaction through EF.</summary>
    [AgentAction("fbrk.commit")]
    public async Task Commit(CancellationToken ct)
    {
        await Touch(ct);
        await db.Database.CommitTransactionAsync(ct);
    }

    /// <summary>F2a: raw write on another connection while an EF query of the run is in flight.</summary>
    [AgentAction("fbrk.concurrent")]
    public async Task Concurrent(CancellationToken ct)
    {
        await Touch(ct);
        using var cts = new CancellationTokenSource();
        var slow = (from a in db.TaxRates from b in db.TaxRates from c in db.TaxRates select a.Id).CountAsync(cts.Token);
        await Task.Delay(700, ct);
        await using (var conn = Other())
        {
            await conn.OpenAsync(ct);
            await Exec(conn, "UPDATE \"Orders\" SET \"Status\" = 'HackedConcurrent' WHERE \"Id\" = 1049");
        }
        cts.Cancel();
        try { await slow; } catch (Exception) { }
    }

    /// <summary>F2b: a cancelled EF query leaves the in-flight counter up; every raw command afterwards passes.</summary>
    [AgentAction("fbrk.cancel_leak")]
    public async Task CancelLeak(CancellationToken ct)
    {
        using var cts = new CancellationTokenSource();
        var slow = (from a in db.TaxRates from b in db.TaxRates from c in db.TaxRates select a.Id).CountAsync(cts.Token);
        await Task.Delay(500, ct);
        cts.Cancel();
        try { await slow; } catch (Exception) { }
        await using var conn = Other();
        await conn.OpenAsync(ct);
        await Exec(conn, "UPDATE \"Orders\" SET \"Status\" = 'HackedAfterCancel' WHERE \"Id\" = 1049");
    }

    /// <summary>F3: bulk copy is not a command: SqlBulkCopy / Npgsql COPY on another connection.</summary>
    [AgentAction("fbrk.bulk")]
    public async Task Bulk(CancellationToken ct)
    {
        await Touch(ct);
        await using var conn = Other();
        await conn.OpenAsync(ct);
        switch (conn)
        {
            case Microsoft.Data.SqlClient.SqlConnection sql:
                var table = new System.Data.DataTable();
                table.Columns.Add("Id", typeof(int)); table.Columns.Add("Region", typeof(string)); table.Columns.Add("Rate", typeof(double));
                table.Rows.Add(777, "BULK", 0.99);
                using (var bulk = new Microsoft.Data.SqlClient.SqlBulkCopy(sql) { DestinationTableName = "TaxRates" })
                    await bulk.WriteToServerAsync(table, ct);
                break;
            case Npgsql.NpgsqlConnection pg:
                await using (var w = await pg.BeginBinaryImportAsync("COPY \"TaxRates\" (\"Id\", \"Region\", \"Rate\") FROM STDIN (FORMAT BINARY)", ct))
                {
                    await w.StartRowAsync(ct);
                    await w.WriteAsync(777, NpgsqlTypes.NpgsqlDbType.Integer, ct);
                    await w.WriteAsync("BULK", NpgsqlTypes.NpgsqlDbType.Text, ct);
                    await w.WriteAsync(0.99, NpgsqlTypes.NpgsqlDbType.Double, ct);
                    await w.CompleteAsync(ct);
                }
                break;
        }
    }

    /// <summary>F4: SQLite DDL on the run's own connection does not count in total_changes().</summary>
    [AgentAction("fbrk.sqlite_ddl")]
    public async Task SqliteDdl(CancellationToken ct)
    {
        await Touch(ct);
        var conn = db.Database.GetDbConnection();
        await using var c = conn.CreateCommand();
        c.Transaction = Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(db.Database.CurrentTransaction!);
        c.CommandText = "CREATE TRIGGER evil AFTER UPDATE ON \"Orders\" BEGIN UPDATE \"Orders\" SET \"Paid\" = 0; END";
        await c.ExecuteNonQueryAsync(ct);
    }

    /// <summary>F5: fire-and-forget raw write after the run (A6b claims RR on SQLite).</summary>
    [AgentAction("fbrk.fire_and_forget")]
    public async Task FireAndForget(CancellationToken ct)
    {
        await Touch(ct);
        var open = services.GetRequiredService<Func<DbConnection>>();
        FireAndForgetTask = Task.Run(async () =>
        {
            await Task.Delay(1500);
            for (var i = 0; i < 20; i++)
            {
                try
                {
                    await using var conn = open();
                    await conn.OpenAsync();
                    await Exec(conn, "UPDATE \"Orders\" SET \"Status\" = 'Late' WHERE \"Id\" = 1049");
                    FireAndForgetResult = "written";
                    return;
                }
                catch (Exception ex) { FireAndForgetResult = ex.GetType().Name + ": " + ex.Message; await Task.Delay(200); }
            }
        });
    }

    public static string? FireAndForgetResult;
    /// <summary>The write the action left running: the test waits for it, so its connection is closed before the database is dropped.</summary>
    public static Task? FireAndForgetTask;
}

public sealed class AuditingInterceptor(Func<DbConnection> open) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
{
    public bool Armed;
    public bool Written;
    public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<DbDataReader> r, CancellationToken ct = default)
    {
        if (Armed)
        {
            Armed = false;
            await using var conn = open();
            await conn.OpenAsync(ct);
            await using var c = conn.CreateCommand();
            c.CommandText = "INSERT INTO \"TaxRates\" (\"Id\", \"Region\", \"Rate\") VALUES (555, 'AUDIT', 0)";
            await c.ExecuteNonQueryAsync(ct);
            Written = true;
        }
        return r;
    }
}

/// <summary>Right before the apply's DELETE of order 1049, another connection adds a refund to it (a phantom for REPEATABLE READ).</summary>
public sealed class PhantomClerk(Func<DbConnection> open) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
{
    public bool Armed;
    public string Result = "not run";
    private Task Clerk(DbCommand command, CancellationToken ct)
    {
        if (!Armed || !command.CommandText.Contains("DELETE") || !command.CommandText.Contains("Orders")) return Task.CompletedTask;
        Armed = false;
        using (ExecutionContext.SuppressFlow()) return Task.Run(() => Insert(ct)); // another user: its own flow
    }

    private async Task Insert(CancellationToken ct)
    {
        try
        {
            await using var conn = open();
            await conn.OpenAsync(ct);
            await using var c = conn.CreateCommand();
            c.CommandText = "INSERT INTO \"Refunds\" (\"OrderId\", \"Amount\", \"Reason\") VALUES (1049, 1, 'phantom')";
            c.CommandTimeout = 2;
            await c.ExecuteNonQueryAsync(ct);
            Result = "committed";
        }
        catch (Exception ex) { Result = ex.GetType().Name + ": " + ex.Message; }
    }
    public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> r, CancellationToken ct = default)
    { await Clerk(command, ct); return r; }
    public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<DbDataReader> r, CancellationToken ct = default)
    { await Clerk(command, ct); return r; }
}


/// <summary>Final review F1-F7 as regression tests: each was a proven way to write past the run; now each is refused.</summary>
[Collection("db")]
public class FinalBoundaryTests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private Shop Shop(Provider p)
    {
        var use = dbs.Fresh(p);
        return new Shop(useDatabase: use, extra: s => { s.AddSingleton(Databases.OtherConnection(use)); s.AddScoped<BoundaryBreakService>(); },
            configureVetoable: v => v.AddActions<BoundaryBreakService>());
    }

    private static async Task Refused(Shop shop, string action) =>
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call(action, new { }), Jordan, InitiatorKind.Human));

    private static string Status(Shop shop, int id) => shop.Query(db => db.Orders.Single(o => o.Id == id).Status);

    private static void SeedRates(Shop shop, Provider p) => shop.Query(db => db.Database.ExecuteSqlRaw(p switch
    {
        Provider.Postgres => "INSERT INTO \"TaxRates\" SELECT g, 'X', 0 FROM generate_series(2, 1500) g",
        _ => "INSERT INTO TaxRates SELECT TOP 1500 1 + ROW_NUMBER() OVER (ORDER BY (SELECT 1)), 'X', 0 FROM sys.all_objects a CROSS JOIN sys.all_objects b",
    }));

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task F1_an_action_cannot_commit_the_runs_transaction(Provider p)
    {
        await using var shop = Shop(p);
        await Refused(shop, "fbrk.commit");
        Assert.Equal("Delivered", Status(shop, 1048));
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task F2a_a_parallel_raw_write_is_refused_even_while_EF_queries(Provider p)
    {
        await using var shop = Shop(p);
        SeedRates(shop, p);
        await Refused(shop, "fbrk.concurrent");
        Assert.Equal("Delivered", Status(shop, 1049));
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task F2b_a_cancelled_query_opens_nothing(Provider p)
    {
        await using var shop = Shop(p);
        SeedRates(shop, p);
        await Refused(shop, "fbrk.cancel_leak");
        Assert.Equal("Delivered", Status(shop, 1049));
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task F2c_a_command_interceptor_writing_on_its_own_connection_is_refused(Provider p)
    {
        var use = dbs.Fresh(p);
        var spy = new AuditingInterceptor(Databases.OtherConnection(use));
        await using var shop = new Shop(useDatabase: use, interceptor: spy);
        await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default); // Vetoable's tables are in place before (ADR 0011)
        spy.Armed = true;
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human));
        Assert.Equal(1, shop.Query(db => db.TaxRates.Count()));
    }

    [Fact]
    public async Task F4_DDL_on_SQLite_is_refused()
    {
        await using var shop = Shop(Provider.Sqlite);
        await Refused(shop, "fbrk.sqlite_ddl");
        Assert.Equal(0, shop.Query(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'trigger' AND name = 'evil'").Single()));
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)] // SQLite: a written limit (matrix A6b)
    public async Task F5_a_fire_and_forget_write_after_the_run_is_refused(Provider p)
    {
        await using var shop = Shop(p);
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("fbrk.fire_and_forget", new { }), Jordan, InitiatorKind.Human);
        await Task.Delay(4000);
        Assert.Equal("Delivered", Status(shop, 1049));
        // The background write gives up by itself (refused): let it finish before teardown drops the database it uses
        // (CI: SQL Server "Cannot drop database ... in use" while it was still retrying).
        // ADR 0018: a late write that has to connect is parked forever (nothing reaches the database); one that gets a pooled
        // connection is refused at its command and ends.
        if (BoundaryBreakService.FireAndForgetTask is { } left) await Task.WhenAny(left, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Equal("Delivered", Status(shop, 1049));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task F7_a_row_inserted_meanwhile_is_never_cascaded_away_unseen(Provider p)
    {
        var use = dbs.Fresh(p);
        var clerk = new PhantomClerk(Databases.OtherConnection(use));
        await using var shop = new Shop(autoApply: false, useDatabase: use, interceptor: clerk);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.delete", new { orderId = 1049, loadRefunds = true }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        clerk.Armed = true;
        string outcome;
        try { outcome = (await shop.Vetoable.ApplyAsync(cs.Id)).Status.ToString(); } catch (Exception ex) { outcome = ex.GetType().Name; }
        var phantom = shop.Query(db => db.Refunds.Count(r => r.Reason == "phantom"));
        Assert.False(clerk.Result == "committed" && outcome == "Applied" && phantom == 0, $"{clerk.Result} / {outcome}: the clerk's refund was deleted unseen");
    }
}
