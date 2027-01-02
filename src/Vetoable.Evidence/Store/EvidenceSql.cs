using System.Data;
using System.Data.Common;
using System.Globalization;

namespace Vetoable;

/// <summary>
/// How each database names Vetoable's tables and stores its values, as the EF Core adapter has them (ADR 0034 §4): the schema
/// <c>vetoable</c> (SQLite has no schemas: the bare table name), a Guid as upper-case text and a time as text on SQLite, a time in
/// UTC on PostgreSQL. Every statement is sent with named parameters only.
/// </summary>
internal sealed class EvidenceSql(VetoableSqlDialect dialect)
{
    public const string Schema = "vetoable";

    public VetoableSqlDialect Dialect { get; } = dialect;

    public string Name(string identifier) => Dialect == VetoableSqlDialect.SqlServer ? $"[{identifier}]" : $"\"{identifier}\"";

    public string Table(string table) => Dialect == VetoableSqlDialect.Sqlite ? Name(table) : $"{Name(Schema)}.{Name(table)}";

    /// <summary>The names of a column list, delimited: "[Id],[Version]".</summary>
    public string Names(params string[] columns) => string.Join(",", columns.Select(Name));

    /// <summary>Insert a row and give back the key the database made for it.</summary>
    public string InsertReturning(string table, string key, string[] columns) =>
        $"INSERT INTO {Table(table)} ({Names(columns)}) VALUES ({string.Join(",", columns.Select(c => "@" + c))})"
        + (Dialect == VetoableSqlDialect.SqlServer ? "; SELECT CAST(SCOPE_IDENTITY() AS bigint);" : $" RETURNING {Name(key)}");

    public string Insert(string table, string[] columns) =>
        $"INSERT INTO {Table(table)} ({Names(columns)}) VALUES ({string.Join(",", columns.Select(c => "@" + c))})";

    /// <summary>The newest row of a query ordered by <paramref name="orderBy"/> descending.</summary>
    public string Newest(string column, string table, string where, string orderBy) => Dialect == VetoableSqlDialect.SqlServer
        ? $"SELECT TOP 1 {Name(column)} FROM {Table(table)} WHERE {where} ORDER BY {Name(orderBy)} DESC"
        : $"SELECT {Name(column)} FROM {Table(table)} WHERE {where} ORDER BY {Name(orderBy)} DESC LIMIT 1";

    /// <summary>
    /// One more entry in the chain's head, counted by the database, before the entry is written: the EF Core store's statement
    /// (EfChangeSetStore.CountInHeadAsync). Its row lock makes two appends to one chain take turns; a chain with no head yet starts
    /// from the entries it has.
    /// </summary>
    public string CountInHead()
    {
        var (heads, audit) = (Table("AuditHeads"), Table("Audit"));
        var insert = $"INSERT INTO {heads} ({Names("ChainId", "Entries", "LastSeq")}) SELECT @chain, COUNT(*) + 1, 0 FROM {audit} WHERE {Name("ChangeSetId")} = @chain";
        return Dialect switch
        {
            VetoableSqlDialect.SqlServer => $"DECLARE @n int; UPDATE {heads} WITH (UPDLOCK, SERIALIZABLE) SET {Name("Entries")} = {Name("Entries")} + 1 WHERE {Name("ChainId")} = @chain; SET @n = @@ROWCOUNT; IF @n = 0 BEGIN {insert}; END;",
            VetoableSqlDialect.PostgreSql => $"{insert.Replace($"INTO {heads} (", $"INTO {heads} AS h (")} ON CONFLICT ({Name("ChainId")}) DO UPDATE SET {Name("Entries")} = h.{Name("Entries")} + 1",
            _ => $"{insert} ON CONFLICT ({Name("ChainId")}) DO UPDATE SET {Name("Entries")} = {Name("Entries")} + 1",
        };
    }

    // ---- values, as the EF Core providers store them ----

    public (object Value, DbType Type) Id(Guid id) =>
        Dialect == VetoableSqlDialect.Sqlite ? (id.ToString().ToUpperInvariant(), DbType.String) : (id, DbType.Guid);

    public (object Value, DbType Type) Time(DateTimeOffset at) => Dialect switch
    {
        VetoableSqlDialect.Sqlite => (at.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture), DbType.String),
        VetoableSqlDialect.PostgreSql => (at.ToUniversalTime(), DbType.DateTimeOffset), // timestamptz takes UTC only; the hash reads UTC anyway
        _ => (at, DbType.DateTimeOffset),
    };

    public static (object Value, DbType Type) Text(string? s) => (s ?? (object)DBNull.Value, DbType.String);
    public static (object Value, DbType Type) Long(long? n) => (n ?? (object)DBNull.Value, DbType.Int64);
    public static (object Value, DbType Type) Int(int n) => (n, DbType.Int32);
    public static (object Value, DbType Type) Flag(bool b) => (b, DbType.Boolean);
}

/// <summary>Commands on the caller's connection, in the caller's transaction.</summary>
internal static class DbCommands
{
    public static DbCommand Command(DbConnection c, DbTransaction? t, string sql, IEnumerable<(string Name, (object Value, DbType Type) Value)> parameters)
    {
        var cmd = c.CreateCommand();
        (cmd.CommandText, cmd.Transaction) = (sql, t);
        foreach (var (name, (value, type)) in parameters)
        {
            var p = cmd.CreateParameter();
            (p.ParameterName, p.Value, p.DbType) = ("@" + name, value, type);
            cmd.Parameters.Add(p);
        }
        return cmd;
    }

    public static async Task<int> ExecAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken ct, params (string, (object, DbType))[] parameters)
    {
        using var cmd = Command(c, t, sql, parameters);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The rows this statement itself changed. On SQL Server the statement says its own count (SET @rows = @@ROWCOUNT), as the
    /// EF Core store's statements do: what ExecuteNonQuery returns there also counts the rows of a trigger that has no SET NOCOUNT ON.
    /// </summary>
    public static async Task<int> CountedAsync(DbConnection c, DbTransaction? t, EvidenceSql sql, string statement, CancellationToken ct, params (string, (object, DbType))[] parameters)
    {
        if (sql.Dialect != VetoableSqlDialect.SqlServer) return await ExecAsync(c, t, statement, ct, parameters).ConfigureAwait(false);
        using var cmd = Command(c, t, statement + "; SET @rows = @@ROWCOUNT;", parameters);
        var rows = cmd.CreateParameter();
        (rows.ParameterName, rows.DbType, rows.Direction) = ("@rows", DbType.Int32, ParameterDirection.Output);
        cmd.Parameters.Add(rows);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return rows.Value is int n ? n : 0;
    }

    public static async Task<object?> ScalarAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken ct, params (string, (object, DbType))[] parameters)
    {
        using var cmd = Command(c, t, sql, parameters);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is { } v and not DBNull ? v : null;
    }
}
