using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Vetoable.EntityFrameworkCore.Tests;
using Xunit.Abstractions;

namespace Vetoable.Matrix.Tests;

/// <summary>A23 with a real retry: the first UPDATE/INSERT of the armed phase fails with a transient provider error.</summary>
public sealed class TransientOnce : DbCommandInterceptor
{
    public bool Armed;
    public int Thrown;
    private void Maybe(DbCommand c)
    {
        if (!Armed) return;
        var sql = c.CommandText.TrimStart();
        if (!(sql.Contains("UPDATE") || sql.Contains("INSERT"))) return;
        Armed = false; Thrown++;
        throw c switch
        {
            Npgsql.NpgsqlCommand => new Npgsql.NpgsqlException("transient", new TimeoutException()),
            _ => new TimeoutException("not used"),
        };
    }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { Maybe(c); return ValueTask.FromResult(r); }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { Maybe(c); return ValueTask.FromResult(r); }
}

[Collection("db")]
public class RealRetryTests(Databases dbs, ITestOutputHelper output)
{
    [Fact]
    public async Task Holds_A23_a_real_retry_reruns_the_whole_dry_run_once()
    {
        var t = new TransientOnce();
        await using var shop = new Shop(autoApply: true, useDatabase: dbs.Fresh(Provider.Postgres, retryOnFailure: true), interceptor: t);
        t.Armed = true;
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 20m, reason = "x" }), Principal.Human("jordan"), InitiatorKind.Human);
        output.WriteLine($"thrown={t.Thrown}; status={cs.Status}; changes={cs.Diff.Changes.Count}; effects={cs.Diff.Effects.Count}");
        Assert.Equal(1, t.Thrown);
        Assert.Equal(ChangeSetStatus.Pending, cs.Status);
        Assert.Single(cs.Diff.Effects);
        t.Armed = true;
        await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"));
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"));
        output.WriteLine($"apply thrown={t.Thrown}; {done.Status} {done.StatusReason}; refunds={shop.Query(db => db.Refunds.Count())}");
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        Assert.Equal(1, shop.Query(db => db.Refunds.Count()));
    }
}
