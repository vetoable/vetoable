using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Vetoable.EntityFrameworkCore;

/// <summary>The three providers Vetoable has SQL for (ADR 0025).</summary>
internal enum SqlKind { Sqlite, Postgres, SqlServer }

/// <summary>The provider's way to say a thing: names, types and JSON reads, so one step is written once.</summary>
internal sealed class SqlDialect(SqlKind kind, ISqlGenerationHelper helper, IModel model)
{
    public SqlKind Kind { get; } = kind;

    public static SqlDialect? For(DbContext app) => app.Database.ProviderName switch
    {
        "Microsoft.EntityFrameworkCore.Sqlite" => new(SqlKind.Sqlite, app.GetService<ISqlGenerationHelper>(), app.Model),
        "Npgsql.EntityFrameworkCore.PostgreSQL" => new(SqlKind.Postgres, app.GetService<ISqlGenerationHelper>(), app.Model),
        "Microsoft.EntityFrameworkCore.SqlServer" => new(SqlKind.SqlServer, app.GetService<ISqlGenerationHelper>(), app.Model),
        _ => null,
    };

    /// <summary>A table of Vetoable, as the provider names it (SQLite has no schemas).</summary>
    public string Table(Type row) { var t = model.FindEntityType(row)!; return helper.DelimitIdentifier(t.GetTableName()!, t.GetSchema()); }
    public string Name(string identifier) => helper.DelimitIdentifier(identifier);

    /// <summary>A text column of at most 256 characters.</summary>
    public string Text256 => Kind switch { SqlKind.Postgres => "character varying(256)", SqlKind.SqlServer => "nvarchar(256)", _ => "TEXT" };
    /// <summary>A text column of at most <paramref name="length"/> characters.</summary>
    public string Text(int length) => Kind switch { SqlKind.Postgres => $"character varying({length})", SqlKind.SqlServer => $"nvarchar({length})", _ => "TEXT" };

    /// <summary>A boolean column that is false for the rows already there (EF stores a bool as INTEGER on SQLite, boolean on PostgreSQL, bit on SQL Server).</summary>
    public string FalseFlag => Kind switch { SqlKind.Postgres => "boolean NOT NULL DEFAULT false", SqlKind.SqlServer => "bit NOT NULL DEFAULT 0", _ => "INTEGER NOT NULL DEFAULT 0" };

    public string Long => Kind == SqlKind.Sqlite ? "INTEGER" : "bigint";
    public string Guid => Kind switch { SqlKind.Postgres => "uuid", SqlKind.SqlServer => "uniqueidentifier", _ => "TEXT" };

    public string Int => Kind switch { SqlKind.Postgres => "integer", _ => Kind == SqlKind.SqlServer ? "int" : "INTEGER" };

    public string EmptyText => Kind == SqlKind.SqlServer ? "N''" : "''";
    public string AddColumn => Kind == SqlKind.SqlServer ? "ADD" : "ADD COLUMN"; // SQL Server says only ADD

    /// <summary>The text at <paramref name="path"/> in a stored JSON column; null when it is not there.</summary>
    public string JsonText(string column, params string[] path) => Kind switch
    {
        SqlKind.Sqlite => $"json_extract({column}, '$.{string.Join('.', path)}')",
        SqlKind.Postgres => $"jsonb_extract_path_text({column}::jsonb, {string.Join(", ", path.Select(p => $"'{p}'"))})",
        _ => $"JSON_VALUE({column}, '$.{string.Join('.', path)}')",
    };

    /// <summary>A statement that reads the columns this step added: SQL Server compiles a batch whole, so the script runs it deferred.</summary>
    public string Deferred(string sql) => Kind == SqlKind.SqlServer ? $"EXEC(N'{sql.Replace("'", "''")}')" : sql;
}

/// <summary>One step: N to N+1, additive only (ADR 0025 §1). The stamp update is added by the runner, not by the step.</summary>
internal sealed record UpgradeStep(int From, Func<SqlDialect, IReadOnlyList<string>> Statements)
{
    public int To => From + 1;
}

/// <summary>The list of steps. A step is never edited after a release; a new bump adds one at the end.</summary>
internal static class UpgradeSteps
{
    public static readonly IReadOnlyList<UpgradeStep> All = [From4To5, From5To6, From6To7, From7To8];

    /// <summary>The oldest version a release can read: the ones before it were written by pre-release builds only.</summary>
    public static int Oldest => All[0].From;

    public static UpgradeStep? From(int version) => All.FirstOrDefault(s => s.From == version);

    /// <summary>ADR 0024 step 1: ChangeSets.AgentId and ActionName, their two indexes, and both filled from the stored JSON.</summary>
    private static UpgradeStep From4To5 => new(4, d =>
    {
        var t = d.Table(typeof(ChangeSetRow));
        string C(string n) => d.Name(n);
        return
        [
            $"ALTER TABLE {t} {d.AddColumn} {C("AgentId")} {d.Text256} NULL",
            $"ALTER TABLE {t} {d.AddColumn} {C("ActionName")} {d.Text256} NOT NULL DEFAULT {d.EmptyText}",
            d.Deferred(Fill(d, "")), // the fill first, so the indexes are built over final values
            $"CREATE INDEX {C("IX_ChangeSets_ActionName_CreatedAtTicks")} ON {t} ({C("ActionName")}, {C("CreatedAtTicks")})",
            $"CREATE INDEX {C("IX_ChangeSets_AgentId_CreatedAtTicks")} ON {t} ({C("AgentId")}, {C("CreatedAtTicks")})",
        ];
    });

    /// <summary>ADR 0026: ChangeSets.IsTrial (false for every row there) and the Components table, the stamp of each component's tables.</summary>
    private static UpgradeStep From5To6 => new(5, d =>
    {
        var t = d.Table(typeof(ChangeSetRow));
        string C(string n) => d.Name(n);
        return
        [
            $"ALTER TABLE {t} {d.AddColumn} {C("IsTrial")} {d.FalseFlag}",
            $"CREATE TABLE {d.Table(typeof(PackageRow))} ({C("Id")} {d.Text(PackageRow.MaxId)} NOT NULL, {C("Version")} {d.Int} NOT NULL, CONSTRAINT {C("PK_Packages")} PRIMARY KEY ({C("Id")}))",
        ];
    });

    /// <summary>ADR 0029: Audit.HashVersion, 1 for every entry there (each was hashed by the version 1 rule, and no hashed field is touched), and the AuditHeads table.</summary>
    private static UpgradeStep From6To7 => new(6, d =>
    [
        $"ALTER TABLE {d.Table(typeof(AuditRow))} {d.AddColumn} {d.Name("HashVersion")} {d.Int} NOT NULL DEFAULT 1",
        // A head per chain (how many entries, the last Seq), counted from the entries there; nothing of the audit table is written.
        $"CREATE TABLE {d.Table(typeof(AuditHeadRow))} ({d.Name("ChainId")} {d.Guid} NOT NULL, {d.Name("Entries")} {d.Long} NOT NULL, {d.Name("LastSeq")} {d.Long} NOT NULL, CONSTRAINT {d.Name("PK_AuditHeads")} PRIMARY KEY ({d.Name("ChainId")}))",
        $"INSERT INTO {d.Table(typeof(AuditHeadRow))} ({d.Name("ChainId")}, {d.Name("Entries")}, {d.Name("LastSeq")}) SELECT {d.Name("ChangeSetId")}, COUNT(*), MAX({d.Name("Seq")}) FROM {d.Table(typeof(AuditRow))} GROUP BY {d.Name("ChangeSetId")}",
        $"CREATE INDEX {d.Name("IX_AuditHeads_LastSeq")} ON {d.Table(typeof(AuditHeadRow))} ({d.Name("LastSeq")})",
    ]);

    /// <summary>ADR 0026 point 31: the ChangeSetInstructions table, filled from the Origin.Instructions of every suggestion already stored (nothing else is written).</summary>
    private static UpgradeStep From7To8 => new(7, d =>
    {
        var t = d.Table(typeof(ChangeSetInstructionRow));
        string C(string n) => d.Name(n);
        return
        [
            $"CREATE TABLE {t} ({C("ChangeSetId")} {d.Guid} NOT NULL, {C("Source")} {d.Text(ChangeSetPageQuery.MaxInstructionSource)} NOT NULL, {C("InstructionId")} {d.Text(ChangeSetPageQuery.MaxInstructionId)} NOT NULL, {C("Version")} {d.Int} NOT NULL, " +
            $"CONSTRAINT {C("PK_ChangeSetInstructions")} PRIMARY KEY ({C("ChangeSetId")}, {C("Source")}, {C("InstructionId")}, {C("Version")}))",
            d.Deferred(InstructionFill(d)),
            $"CREATE INDEX {C("IX_ChangeSetInstructions_Source_InstructionId")} ON {t} ({C("Source")}, {C("InstructionId")})",
        ];
    });

    /// <summary>
    /// One row per instruction in each stored suggestion's Origin, read from its JSON by the provider, in lower case, once per (source, id, version), and only what
    /// <see cref="ChangeSetPageQuery.IsIndexable"/> says the index holds (the same rule, in SQL: ASCII letters, digits and . _ : -, 1 to 64 and 1 to 256 characters).
    /// </summary>
    private static string InstructionFill(SqlDialect d)
    {
        var (t, cs, json) = (d.Table(typeof(ChangeSetInstructionRow)), d.Table(typeof(ChangeSetRow)), d.Name("Json"));
        var cols = $"({d.Name("ChangeSetId")}, {d.Name("Source")}, {d.Name("InstructionId")}, {d.Name("Version")})";
        var (ms, mi) = (ChangeSetPageQuery.MaxInstructionSource, ChangeSetPageQuery.MaxInstructionId);
        return d.Kind switch
        {
            SqlKind.Sqlite => $"INSERT INTO {t} {cols} SELECT DISTINCT c.{d.Name("Id")}, lower(json_extract(e.value, '$.Source')), lower(json_extract(e.value, '$.Id')), json_extract(e.value, '$.Version') " +
                              $"FROM {cs} c, json_each(c.{json}, '$.Origin.Instructions') e " +
                              $"WHERE length(json_extract(e.value, '$.Source')) BETWEEN 1 AND {ms} AND length(json_extract(e.value, '$.Id')) BETWEEN 1 AND {mi} " +
                              $"AND json_extract(e.value, '$.Source') NOT GLOB '*[^A-Za-z0-9._:-]*' AND json_extract(e.value, '$.Id') NOT GLOB '*[^A-Za-z0-9._:-]*'",
            // jsonb_typeof guards a null or a non-array "Instructions": jsonb_array_elements would raise on it.
            SqlKind.Postgres => $"INSERT INTO {t} {cols} SELECT DISTINCT c.{d.Name("Id")}, lower(e->>'Source'), lower(e->>'Id'), (e->>'Version')::integer " +
                                $"FROM {cs} c CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(c.{json}::jsonb -> 'Origin' -> 'Instructions') = 'array' THEN c.{json}::jsonb -> 'Origin' -> 'Instructions' ELSE '[]'::jsonb END) e " +
                                $"WHERE length(e->>'Source') BETWEEN 1 AND {ms} AND length(e->>'Id') BETWEEN 1 AND {mi} AND e->>'Source' ~ '^[A-Za-z0-9._:-]+$' AND e->>'Id' ~ '^[A-Za-z0-9._:-]+$'",
            _ => $"INSERT INTO {t} {cols} SELECT DISTINCT c.{d.Name("Id")}, lower(e.Source), lower(e.Id), e.Version FROM {cs} c CROSS APPLY OPENJSON(c.{json}, '$.Origin.Instructions') " +
                 $"WITH (Source nvarchar(300) '$.Source', Id nvarchar(300) '$.Id', Version int '$.Version') e " +
                 $"WHERE len(e.Source) BETWEEN 1 AND {ms} AND len(e.Id) BETWEEN 1 AND {mi} " +
                 $"AND e.Source COLLATE Latin1_General_BIN NOT LIKE '%[^A-Za-z0-9._:-]%' AND e.Id COLLATE Latin1_General_BIN NOT LIKE '%[^A-Za-z0-9._:-]%'",
        };
    }

    /// <summary>
    /// What runs at every start once the tables are current: rows an older instance wrote after the upgrade have an empty
    /// ActionName; they are filled from their JSON. It seeks the ActionName index for the empty value, so it reads no more than
    /// the rows it fills. (A row whose JSON has no action name stays empty and is looked at again each start: none are written.)
    /// </summary>
    public static IReadOnlyList<string> Heal(SqlDialect d) => [d.Deferred(Fill(d, $" WHERE {d.Name("ActionName")} = {d.EmptyText}"))];

    private static string Fill(SqlDialect d, string where)
    {
        var json = d.Name("Json");
        return $"UPDATE {d.Table(typeof(ChangeSetRow))} SET {d.Name("ActionName")} = COALESCE({d.JsonText(json, "Action", "ActionName")}, {d.EmptyText}), " +
               $"{d.Name("AgentId")} = COALESCE({d.JsonText(json, "Author", "Actor", "Id")}, " +
               $"CASE WHEN {d.JsonText(json, "Author", "Kind")} = 'Agent' THEN {d.JsonText(json, "Author", "Id")} END){where}";
    }
}
