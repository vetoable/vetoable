using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// ADR 0026 §5.3: the tables of packages. A stamp row per package in <c>vetoable.Packages</c>; a fresh package's tables are
/// created from its model together with its stamp, an older stamp runs its steps (each in one transaction with the stamp's
/// compare-and-set, as ADR 0025 §2-3), a newer one stops. The core's stamp is read before and after every step and must not move.
/// </summary>
internal static class PackageTables
{
    /// <summary>On an entity a package mapped: the package's id.</summary>
    internal const string PackageAnnotation = "Vetoable:Package";

    internal const string NewerText = "The tables of package '{0}' are at schema version {1}, which is newer than this version of the package knows ({2}). " +
        "Vetoable leaves them as they are and does not start on them. Start the app with the package version that wrote them, or a newer one.";

    internal const string SwitchedOffText = "The tables of package '{0}' are at schema version {1}; this version needs {2}. The upgrade only adds, but UpgradeTables is off. " +
        "Print the SQL with `vetoable upgrade --script`, have it run once, and start the app again. Vetoable has changed nothing.";

    internal const string FreshOffText = "The tables of package '{0}' are not in this database yet, and UpgradeTables is off. Print the SQL with `vetoable upgrade --script` " +
        "(or VetoableUpgrade.ScriptAsync), have it run once, and start the app again. Vetoable has changed nothing.";

    internal const string RefusedText = "Package '{0}' step {1} to {2}: {3}. Vetoable has changed nothing.";

    private static readonly string[] CoreTables = ["ChangeSets", "ChangeSetRecords", "Audit", "Outbox", "Questions", "Schema", "Packages"];

    /// <summary>For tests: runs after a step's statements and before its transaction ends.</summary>
    internal static readonly AsyncLocal<Func<DbContext, string, int, Task>?> BeforeEnd = new();

    public static IReadOnlyList<IVetoablePackageSchema> Of(DbContext app) => Of(app.GetService<IDbContextOptions>());

    public static IReadOnlyList<IVetoablePackageSchema> Of(IDbContextOptions options) =>
        options.FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider?.GetServices<IVetoablePackageSchema>().ToList() ?? [];

    /// <summary>The package's entities added to the app's model (not migrated, hidden from agents), checked against the naming rule.</summary>
    public static void AddModel(ModelBuilder b, IVetoablePackageSchema package, bool excludeFromMigrations)
    {
        var before = b.Model.GetEntityTypes().Select(t => t.ClrType).ToHashSet();
        var taken = before.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        package.Map(b);
        foreach (var type in b.Model.GetEntityTypes().Where(t => !before.Contains(t.ClrType)).ToList())
        {
            // A change names an entity by its short name, and a package's rows are read by the package's rights: a short name an app entity (or another
            // package's) already has would hand that entity's read decision to the package's right. Refused here, at startup, with the way out.
            if (!taken.Add(type.ClrType.Name)) // also two entities of this package with one short name
                throw new InvalidOperationException($"Package '{package.PackageId}': its entity {type.ClrType.FullName} has the short name '{type.ClrType.Name}', which another entity of this app already has. " +
                                                    "Vetoable names entities by their short names, so rename the package's class (for example 'Pro" + type.ClrType.Name + "').");
            var (name, schema) = (type.GetTableName(), type.GetSchema());
            if (name is null || !name.StartsWith(package.PackageId + "_", StringComparison.Ordinal) || schema is not (null or VetoableModelBuilderExtensions.Schema))
                throw new InvalidOperationException($"Package '{package.PackageId}': the table of {type.DisplayName()} is '{schema}.{name}'; it must be named {package.PackageId}_<Name> in the schema \"{VetoableModelBuilderExtensions.Schema}\".");
            var entity = b.Entity(type.ClrType);
            entity.ToTable(name, VetoableModelBuilderExtensions.Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            entity.HasAnnotation(VetoableModelBuilderExtensions.InternalAnnotation, true);
            entity.HasAnnotation(PackageAnnotation, package.PackageId);
        }
    }

    /// <summary>
    /// The short-name rule again on the finished model (startup): a host that replaced EF's model customizer may add an entity after Vetoable's customizer ran,
    /// so <see cref="AddModel"/> could not see it. A package's entity may share its short name with no other entity.
    /// </summary>
    public static void ThrowIfShortNameClash(Microsoft.EntityFrameworkCore.Metadata.IReadOnlyModel model)
    {
        var types = model.GetEntityTypes().Where(t => !t.HasSharedClrType).ToList();
        foreach (var package in types.Where(t => t.FindAnnotation(PackageAnnotation) is not null))
            if (types.FirstOrDefault(t => t != package && t.ClrType.Name == package.ClrType.Name) is { } other)
                throw new InvalidOperationException($"Package '{package.FindAnnotation(PackageAnnotation)!.Value}': its entity {package.ClrType.FullName} has the short name '{package.ClrType.Name}', which {other.ClrType.FullName} of this app also has. " +
                                                    "Vetoable names entities by their short names, so rename the package's class (for example 'Pro" + package.ClrType.Name + "').");
    }

    public static async Task EnsureAsync(DbContext app, CancellationToken ct = default)
    {
        foreach (var package in Of(app)) await EnsureAsync(app, package, ct);
    }

    private static async Task<int?> ReadStampAsync(DbContext app, string id, CancellationToken ct) =>
        await app.Set<PackageRow>().AsNoTracking().Where(r => r.Id == id).Select(r => (int?)r.Version).SingleOrDefaultAsync(ct);

    private static async Task EnsureAsync(DbContext app, IVetoablePackageSchema package, CancellationToken ct)
    {
        var db = app.Database;
        var before = db.GetCommandTimeout();
        db.SetCommandTimeout(TimeSpan.FromMinutes(10));
        try
        {
            while (true)
            {
                var found = await ReadStampAsync(app, package.PackageId, ct);
                if (found is null)
                {
                    if (!VetoableUpgrade.Enabled(app)) throw new InvalidOperationException(string.Format(FreshOffText, package.PackageId));
                    if (await CreateAsync(app, package, ct)) return;
                    continue;
                }
                if (found == package.SchemaVersion) return;
                if (found > package.SchemaVersion) throw new InvalidOperationException(string.Format(NewerText, package.PackageId, found, package.SchemaVersion));
                if (!VetoableUpgrade.Enabled(app)) throw new InvalidOperationException(string.Format(SwitchedOffText, package.PackageId, found, package.SchemaVersion));
                var step = package.Steps[found.Value - 1];
                var dialect = SqlDialect.For(app) ?? throw new InvalidOperationException($"Vetoable has no upgrade SQL for {db.ProviderName}.");
                if (await RunStepAsync(app, dialect, package, step, ct)) Note(app, $"Vetoable upgraded the tables of package '{package.PackageId}' from schema version {step.From} to {step.To}.");
            }
        }
        finally { db.SetCommandTimeout(before); }
    }

    private static void Note(DbContext app, string said)
    {
        var sp = app.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;
        sp?.GetService<VetoableHealth>()?.Note(said);
    }

    private static async Task<PackageContext> NewContextAsync(DbContext app, IVetoablePackageSchema package)
    {
        var builder = new DbContextOptionsBuilder();
        foreach (var extension in app.GetService<IDbContextOptions>().Extensions)
            ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(extension);
        builder.ReplaceService<IModelCustomizer, RelationalModelCustomizer>();
        VetoableTables.SaidOnce(builder, app); // the app's model holds the package's tables too
        var connection = app.Database.GetDbConnection();
        var tables = new PackageContext(builder.Options, package);
        if (connection.State == System.Data.ConnectionState.Open) tables.Database.SetDbConnection(connection);
        await Task.CompletedTask;
        return tables;
    }

    /// <summary>Packages with no stamp yet: their tables are made at the first start, or by the script when UpgradeTables is off.</summary>
    internal static async Task<List<IVetoablePackageSchema>> FreshAsync(DbContext app, CancellationToken ct)
    {
        var fresh = new List<IVetoablePackageSchema>();
        foreach (var package in Of(app)) if (await ReadStampAsync(app, package.PackageId, ct) is null) fresh.Add(package);
        return fresh;
    }

    /// <summary>The SQL that makes a fresh package's tables and writes its stamp.</summary>
    internal static async Task<string> CreateScriptAsync(DbContext app, SqlDialect d, IVetoablePackageSchema package)
    {
        await using var tables = await NewContextAsync(app, package);
        var stamp = $"INSERT INTO {d.Table(typeof(PackageRow))} ({d.Name("Id")}, {d.Name("Version")}) VALUES ('{package.PackageId}', {package.SchemaVersion})";
        return AbsentGuardSql(d, package) + tables.Database.GenerateCreateScript().TrimEnd() + "\n" + stamp + ";\n";
    }

    /// <summary>A fresh package: its tables and its stamp in one transaction. False when another instance did it first (read the stamp again).</summary>
    private static async Task<bool> CreateAsync(DbContext app, IVetoablePackageSchema package, CancellationToken ct)
    {
        await using var tables = await NewContextAsync(app, package);
        try
        {
            await using var tx = await tables.Database.BeginTransactionAsync(ct);
            await tables.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(ct);
            await tables.Database.ExecuteSqlRawAsync(
                $"INSERT INTO {Table(tables)} ({tables.GetService<ISqlGenerationHelper>().DelimitIdentifier("Id")}, {tables.GetService<ISqlGenerationHelper>().DelimitIdentifier("Version")}) VALUES ({{0}}, {{1}})",
                [package.PackageId, package.SchemaVersion], ct);
            await tx.CommitAsync(ct);
            Note(app, $"Vetoable created the tables of package '{package.PackageId}' at schema version {package.SchemaVersion}.");
            return true;
        }
        catch (Exception)
        {
            if (await ReadStampAsync(app, package.PackageId, ct) is not null) return false; // another instance created them first
            throw;
        }
    }

    private static string Table(DbContext ctx) =>
        ctx.GetService<ISqlGenerationHelper>().DelimitIdentifier("Packages", VetoableModelBuilderExtensions.Schema);

    private static readonly Regex Refused = new(@"(?<![A-Za-z0-9_])(DROP|DELETE|TRUNCATE|EXEC|EXECUTE|DO|RENAME|SCHEMA|GRANT|REVOKE|PRAGMA|ATTACH|COPY|CALL|MERGE|OUTPUT)(?![A-Za-z0-9_])|ALTER\s+COLUMN|ALTER\s+TABLE\s+\S+\s+ALTER(?![A-Za-z0-9_])", // PostgreSQL: COLUMN is optional after ALTER
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Into = new(@"(?<![A-Za-z0-9_])INTO(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex InsertInto = new(@"^\s*INSERT\s+INTO(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string Ident = @"(?:""[^""]+""|\[[^\]]+\]|`[^`]+`|\w+)";
    private static readonly Regex Target = new($@"^\s*(?:CREATE\s+TABLE(?:\s+IF\s+NOT\s+EXISTS)?|CREATE\s+(?:UNIQUE\s+)?INDEX\s+{Ident}\s+ON|ALTER\s+TABLE|INSERT\s+INTO|UPDATE)\s+(?:{Ident}\s*\.\s*)?({Ident})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Why a statement of a package's step is refused, or null. A seat belt against mistakes, not a security boundary: a package runs in
    /// the app's process with its DbContext and is as trusted as the app's own code. One statement (no ";"), no comments, no drop, delete,
    /// truncate, execute, rename, schema or grant words anywhere, create or alter only of tables and indexes, and its target is a table of
    /// the package (<c>&lt;id&gt;_Name</c>), never one of Vetoable's or the app's.
    /// </summary>
    internal static string? WhyRefused(string packageId, string sql)
    {
        if (sql.Contains(';')) return "a step is one statement at a time (no \";\")";
        if (sql.Contains("--") || sql.Contains("/*") || sql.Contains("*/")) return "a step has no SQL comments";
        if (Refused.Match(sql) is { Success: true } word) return $"it has '{word.Value.Trim()}', which a step never does";
        if (Target.Match(sql) is not { Success: true } target) return "a step only creates tables and indexes, alters tables, inserts or updates";
        // A second INTO after the target is a write to another table (SQL Server's UPDATE ... OUTPUT ... INTO other; SELECT ... INTO other).
        if (Into.Matches(sql).Count > (InsertInto.IsMatch(sql) ? 1 : 0)) return "it has a second INTO, which would write to another table";
        var table = target.Groups[1].Value.Trim('"', '[', ']', '`');
        if (!table.StartsWith(packageId + "_", StringComparison.OrdinalIgnoreCase)) return $"its table '{table}' is not one of the package's ('{packageId}_<Name>')";
        foreach (var core in CoreTables)
            if (Regex.IsMatch(sql, $@"(?<![A-Za-z0-9_]){core}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return $"it names '{core}', a table of Vetoable's core";
        return null;
    }

    /// <summary>The statements of a step, refused when they could reach what is not the package's (see <see cref="WhyRefused"/>).</summary>
    internal static IReadOnlyList<string> Checked(IVetoablePackageSchema package, PackageStep step, SqlDialect dialect)
    {
        var statements = step.Statements(new PackageSql(dialect));
        foreach (var sql in statements)
            if (WhyRefused(package.PackageId, sql) is { } why) throw new InvalidOperationException(string.Format(RefusedText, package.PackageId, step.From, step.To, why));
        return statements;
    }

    private static string Stamp(SqlDialect d, string id, PackageStep step) =>
        $"UPDATE {d.Table(typeof(PackageRow))} SET {d.Name("Version")} = {step.To} WHERE {d.Name("Id")} = '{id}' AND {d.Name("Version")} = {step.From}";

    private static async Task<bool> RunStepAsync(DbContext app, SqlDialect dialect, IVetoablePackageSchema package, PackageStep step, CancellationToken ct)
    {
        var db = app.Database;
        var statements = Checked(package, step, dialect);
        return await db.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.BeginTransactionAsync(ct);
            if (await db.ExecuteSqlRawAsync(Stamp(dialect, package.PackageId, step), ct) != 1) { await tx.RollbackAsync(ct); return false; }
            var core = await VetoableUpgrade.ReadStampAsync(app, ct);
            foreach (var sql in statements) await db.ExecuteSqlRawAsync(sql, ct);
            if (BeforeEnd.Value is { } hook) await hook(app, package.PackageId, step.From);
            if (await VetoableUpgrade.ReadStampAsync(app, ct) != core)
                throw new InvalidOperationException(string.Format(RefusedText, package.PackageId, step.From, step.To, "it moved Vetoable's own schema stamp")); // the transaction ends unfinished
            await tx.CommitAsync(ct);
            return true;
        });
    }

    /// <summary>The steps this database still needs for packages, as script text (after the core's, in the same transaction).</summary>
    internal static async Task<List<(IVetoablePackageSchema Package, PackageStep Step)>> PendingAsync(DbContext app, CancellationToken ct)
    {
        var pending = new List<(IVetoablePackageSchema, PackageStep)>();
        foreach (var package in Of(app))
        {
            var found = await ReadStampAsync(app, package.PackageId, ct);
            if (found is null) continue; // no stamp: a fresh package, made at host start, or by the script's "create its tables" part (see FreshAsync)
            if (found > package.SchemaVersion) throw new InvalidOperationException(string.Format(NewerText, package.PackageId, found, package.SchemaVersion));
            for (var v = found.Value; v < package.SchemaVersion; v++) pending.Add((package, package.Steps[v - 1]));
        }
        return pending;
    }

    /// <summary>The script's own check, for a fresh package, that its stamp is absent: run twice, it stops with a plain message instead of failing on CREATE TABLE (as the core's steps guard theirs).</summary>
    internal static string AbsentGuardSql(SqlDialect d, IVetoablePackageSchema c)
    {
        var exists = $"SELECT 1 FROM {d.Table(typeof(PackageRow))} WHERE {d.Name("Id")} = '{c.PackageId}'";
        var says = $"Package {c.PackageId} already has its tables: nothing was changed.";
        return d.Kind switch
        {
            SqlKind.Postgres => $"DO $$ BEGIN IF EXISTS ({exists}) THEN RAISE EXCEPTION '{says}'; END IF; END $$;\n",
            SqlKind.SqlServer => $"IF EXISTS ({exists}) THROW 50000, '{says}', 1;\n",
            _ => $"-- Check first: {exists}; must return no row.\n",
        };
    }

    internal static string StampSql(SqlDialect d, IVetoablePackageSchema c, PackageStep step) => Stamp(d, c.PackageId, step);

    internal static string GuardSql(SqlDialect d, IVetoablePackageSchema c, PackageStep step)
    {
        var read = $"SELECT {d.Name("Version")} FROM {d.Table(typeof(PackageRow))} WHERE {d.Name("Id")} = '{c.PackageId}'";
        var says = $"Package {c.PackageId} is not at schema version {step.From}: nothing was changed.";
        return d.Kind switch
        {
            SqlKind.Postgres => $"DO $$ BEGIN IF ({read}) IS DISTINCT FROM {step.From} THEN RAISE EXCEPTION '{says}'; END IF; END $$;\n",
            SqlKind.SqlServer => $"IF ({read}) <> {step.From} THROW 50000, '{says}', 1;\n",
            _ => $"-- Check first: {read}; must say {step.From}.\n",
        };
    }
}

/// <summary>
/// Only one package's entities: creates its tables. Its options are the app's, as the core's own tables context takes them, so it adds
/// no service provider; <see cref="VetoableModelCacheKeyFactory"/> keeps one package's model apart from another's.
/// </summary>
internal sealed class PackageContext(DbContextOptions options, IVetoablePackageSchema package) : DbContext(options)
{
    public IVetoablePackageSchema Package { get; } = package;
    protected override void OnModelCreating(ModelBuilder b) => PackageTables.AddModel(b, Package, excludeFromMigrations: false);
}
