using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore;

/// <summary>Reads triggers, rules and foreign-key actions from the database's own catalog, per provider.</summary>
internal static class Catalog
{
    public sealed record ForeignKeyAction(string Name, string Dependent, string Principal, string Action);

    public static Task<List<(string Table, string Trigger)>> TriggersAsync(DbContext ctx) => Provider(ctx) switch
    {
        "sqlserver" => Rows(ctx, "SELECT OBJECT_NAME(parent_id), name FROM sys.triggers WHERE parent_class = 1 AND is_disabled = 0", r => (r.GetString(0), r.GetString(1))),
        "pg" => Rows(ctx, "SELECT c.relname, t.tgname FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid WHERE NOT t.tgisinternal", r => (r.GetString(0), r.GetString(1))),
        "sqlite" => Rows(ctx, "SELECT tbl_name, name FROM sqlite_master WHERE type = 'trigger'", r => (r.GetString(0), r.GetString(1))),
        _ => Task.FromResult(new List<(string, string)>()),
    };

    public static Task<List<(string Table, string Rule)>> RulesAsync(DbContext ctx) => Provider(ctx) switch
    {
        "pg" => Rows(ctx, "SELECT tablename, rulename FROM pg_rules WHERE schemaname NOT IN ('pg_catalog', 'information_schema')", r => (r.GetString(0), r.GetString(1))),
        _ => Task.FromResult(new List<(string, string)>()),
    };

    public static async Task<List<ForeignKeyAction>> ForeignKeyActionsAsync(DbContext ctx)
    {
        switch (Provider(ctx))
        {
            case "sqlserver":
                return await Rows(ctx, """
                    SELECT fk.name, OBJECT_NAME(fk.parent_object_id), OBJECT_NAME(fk.referenced_object_id),
                           fk.delete_referential_action_desc + '/' + fk.update_referential_action_desc
                    FROM sys.foreign_keys fk
                    WHERE fk.delete_referential_action <> 0 OR fk.update_referential_action <> 0
                    """, r => new ForeignKeyAction(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
            case "pg":
                return await Rows(ctx, """
                    SELECT con.conname, dep.relname, prin.relname, con.confdeltype::text || '/' || con.confupdtype::text
                    FROM pg_constraint con
                    JOIN pg_class dep ON dep.oid = con.conrelid
                    JOIN pg_class prin ON prin.oid = con.confrelid
                    WHERE con.contype = 'f' AND (con.confdeltype IN ('c', 'n', 'd') OR con.confupdtype IN ('c', 'n', 'd'))
                    """, r => new ForeignKeyAction(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
            case "sqlite":
                var tables = await Rows(ctx, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'", r => r.GetString(0));
                var result = new List<ForeignKeyAction>();
                foreach (var t in tables)
                    result.AddRange(await Rows(ctx, $"SELECT \"table\", on_delete, on_update, id FROM pragma_foreign_key_list('{t.Replace("'", "''")}')",
                        r => new ForeignKeyAction($"{t}#{r.GetInt64(3)}", t, r.GetString(0), $"{r.GetString(1)}/{r.GetString(2)}")));
                return result.Where(f => f.Action.Split('/').Any(a => a is "CASCADE" or "SET NULL" or "SET DEFAULT")).ToList();
            default:
                return [];
        }
    }

    private static string Provider(DbContext ctx) => ctx.Database.ProviderName switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => "sqlserver",
        "Npgsql.EntityFrameworkCore.PostgreSQL" => "pg",
        "Microsoft.EntityFrameworkCore.Sqlite" => "sqlite",
        _ => "other",
    };

    private static async Task<List<T>> Rows<T>(DbContext ctx, string sql, Func<DbDataReader, T> read)
    {
        var conn = ctx.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) await conn.OpenAsync();
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            await using var r = await cmd.ExecuteReaderAsync();
            var list = new List<T>();
            while (await r.ReadAsync()) list.Add(read(r));
            return list;
        }
        finally { if (opened) await conn.CloseAsync(); }
    }
}
