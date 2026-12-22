using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// The database's own count of rows the run's transaction changed, compared with the rows EF sent (ADR 0004 §3). Catches what
/// no guard can see: triggers, rules, database cascades, raw writes on the run's connection. PostgreSQL and SQLite; SQL Server
/// has no equivalent (a written limit, covered by the catalog check and the canary).
/// </summary>
internal static class FactCheck
{
    public static bool Supported(DbContext ctx) => Kind(ctx) is "pg" or "sqlite";

    public static long? RowsChanged(VetoableRun run) => Kind(run.Context) switch
    {
        "pg" => Scalar(run, "SELECT COALESCE(SUM(n_tup_ins + n_tup_upd + n_tup_del), 0) FROM pg_stat_xact_user_tables"),
        "sqlite" => Scalar(run, "SELECT total_changes()"),
        _ => null,
    };

    /// <summary>PostgreSQL: rows changed per table in this transaction (for declared triggers, ADR 0004 §5).</summary>
    public static Dictionary<string, long> RowsByTable(VetoableRun run)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (Kind(run.Context) != "pg") return result;
        using var cmd = run.Connection.CreateCommand();
        cmd.CommandText = "SELECT relname, n_tup_ins + n_tup_upd + n_tup_del FROM pg_stat_xact_user_tables WHERE n_tup_ins + n_tup_upd + n_tup_del > 0";
        cmd.Transaction = run.Context.Database.CurrentTransaction?.GetDbTransaction();
        run.Own(cmd, () =>
        {
            using var r = cmd.ExecuteReader();
            while (r.Read()) result[r.GetString(0)] = r.GetInt64(1);
            return 0;
        });
        return result;
    }

    /// <summary>SQLite: DDL (a new trigger, a dropped table) changes no rows but changes the schema (final review F4).</summary>
    public static long? SchemaVersion(VetoableRun run) => Kind(run.Context) == "sqlite" ? Scalar(run, "PRAGMA schema_version") : null;

    private static string Kind(DbContext ctx) => ctx.Database.ProviderName switch
    {
        "Npgsql.EntityFrameworkCore.PostgreSQL" => "pg",
        "Microsoft.EntityFrameworkCore.Sqlite" => "sqlite",
        _ => "other",
    };

    private static long Scalar(VetoableRun run, string sql)
    {
        using var cmd = run.Connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = run.Context.Database.CurrentTransaction?.GetDbTransaction();
        return run.Own(cmd, () => Convert.ToInt64(cmd.ExecuteScalar()));
    }
}
