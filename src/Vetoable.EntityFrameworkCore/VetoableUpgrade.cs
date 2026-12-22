using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// ADR 0025: Vetoable upgrades its own tables, one additive step per schema version, each in one transaction with its stamp.
/// The stamp update comes first and is a compare-and-set: of two instances starting at once, one changes the row and the other
/// finds it changed already and does nothing.
/// </summary>
internal static class VetoableUpgrade
{
    /// <summary>Set to a file name by <c>vetoable upgrade --script</c>: the app writes the pending SQL there and stops.</summary>
    internal const string ScriptVariable = UpgradeVariable.Name;

    internal const string ScriptModeText = "Vetoable is printing the upgrade script (VETOABLE_UPGRADE_SCRIPT is set) and changes nothing in this database: " +
        "no upgrade, no tables, no background work.";

    /// <summary>For tests: runs after a step's statements and before its transaction ends - a crash can be injected here.</summary>
    internal static readonly AsyncLocal<Func<int, Task>?> BeforeEnd = new();

    /// <summary>For tests: runs once an instance has read the old stamp and decided to run a step, before it tries - two instances can be made to arrive together.</summary>
    internal static readonly AsyncLocal<Func<int, Task>?> BeforeStep = new();

    internal static bool ScriptRequested => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ScriptVariable));

    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(10);

    internal const string NewerText =
        "Vetoable's tables in this database are at schema version {0}, which is newer than this version of Vetoable knows ({1}). " +
        "This version leaves them as they are and does not start on them. Start the app with the Vetoable version that wrote " +
        "them, or a newer one.";

    internal const string PreReleaseText =
        "Vetoable's tables in this database were written by a pre-release build (schema version {0}); this version needs {1} and " +
        "has no upgrade for them, because no release ever wrote that schema. Vetoable has changed nothing. Point the app at a " +
        "database that has no Vetoable tables yet, or keep this one for the build that wrote it. If its audit log must be " +
        "kept, export it first with your database's own tools (docs/limits.md, \"Upgrading Vetoable's tables\").";

    internal const string SwitchedOffText =
        "Vetoable's tables in this database are at schema version {0}; this version needs {1}. The upgrade only adds columns and " +
        "indexes and keeps the audit log as it is, but UpgradeTables is off. Print the SQL with `vetoable upgrade --script` " +
        "(or VetoableUpgrade.ScriptAsync), have it run once, and start the app again. Vetoable has changed nothing.";

    internal static string Text(string format, int? found) =>
        string.Format(CultureInfo.InvariantCulture, format, found?.ToString(CultureInfo.InvariantCulture) ?? "none", VetoableSchemaRow.Current);

    /// <summary>
    /// The SQL of the steps this database still needs, for its provider, as a script a DBA can run once. It changes nothing.
    /// </summary>
    public static async Task<string> ScriptAsync(DbContext app, CancellationToken ct = default)
    {
        var dialect = SqlDialect.For(app) ?? throw new InvalidOperationException($"Vetoable has no upgrade SQL for {app.Database.ProviderName}.");
        if (!await VetoableTables.ArePresentAsync(app)) return "-- Vetoable's tables are not in this database yet; Vetoable creates them at its first start. Nothing to run.\n";
        var found = await ReadStampAsync(app, ct);
        if (found is null || found > VetoableSchemaRow.Current || found < UpgradeSteps.Oldest)
            throw new InvalidOperationException(Text(found > VetoableSchemaRow.Current ? NewerText : PreReleaseText, found));
        var coreSteps = new List<UpgradeStep>();
        for (var step = found == VetoableSchemaRow.Current ? null : UpgradeSteps.From(found.Value); step is not null; step = UpgradeSteps.From(step.To)) coreSteps.Add(step);
        // A package's stamp lives in vetoable.Packages, which a core older than schema version 6 does not have yet: its steps are for the next run of the script.
        var components = found == VetoableSchemaRow.Current ? await PackageTables.PendingAsync(app, ct) : [];
        var fresh = found == VetoableSchemaRow.Current ? await PackageTables.FreshAsync(app, ct) : [];
        if (coreSteps.Count == 0 && components.Count == 0 && fresh.Count == 0) return $"-- Vetoable's tables are at schema version {found}. Nothing to run.\n";
        var text = new StringBuilder($"-- Vetoable: upgrade the tables from schema version {found} to {VetoableSchemaRow.Current}"
            + (components.Count + fresh.Count > 0 ? $" and the tables of {string.Join(", ", components.Select(c => c.Package.PackageId).Concat(fresh.Select(f => f.PackageId)).Distinct())}" : "") + ".\n"
            + "-- Run once, as one script, while no older instance of the app runs. It only adds columns and indexes and fills them;\n"
            + "-- it does not change the audit log. If the check at the top fails, nothing has been changed.\n");
        if (dialect.Kind == SqlKind.Sqlite) text.Append("-- With the sqlite3 shell, put `.bail on` first.\n");
        if (dialect.Kind == SqlKind.SqlServer) text.Append("SET XACT_ABORT ON;\n");
        text.Append(dialect.Kind switch { SqlKind.SqlServer => "BEGIN TRANSACTION;\n", SqlKind.Sqlite => "BEGIN IMMEDIATE;\n", _ => "BEGIN;\n" });
        foreach (var step in coreSteps)
        {
            text.Append(Guard(dialect, step)).Append(Stamp(dialect, step) + ";\n");
            foreach (var sql in step.Statements(dialect)) text.Append(sql).Append(";\n");
        }
        foreach (var package in fresh)
        {
            text.Append($"-- Package {package.PackageId}: create its tables (schema version {package.SchemaVersion}).\n");
            text.Append(await PackageTables.CreateScriptAsync(app, dialect, package));
        }
        foreach (var (package, step) in components)
        {
            text.Append($"-- Package {package.PackageId}: schema version {step.From} to {step.To}.\n");
            text.Append(PackageTables.GuardSql(dialect, package, step)).Append(PackageTables.StampSql(dialect, package, step) + ";\n");
            foreach (var sql in PackageTables.Checked(package, step, dialect)) text.Append(sql).Append(";\n");
        }
        return text.Append(dialect.Kind == SqlKind.SqlServer ? "COMMIT TRANSACTION;\n" : "COMMIT;\n").ToString();
    }

    private static string Stamp(SqlDialect d, UpgradeStep step) =>
        $"UPDATE {d.Table(typeof(VetoableSchemaRow))} SET {d.Name("Version")} = {step.To} WHERE {d.Name("Id")} = 1 AND {d.Name("Version")} = {step.From}";

    /// <summary>The script's own check that the stamp is the one the step starts from (the app's check is the compare-and-set).</summary>
    private static string Guard(SqlDialect d, UpgradeStep step)
    {
        var read = $"SELECT {d.Name("Version")} FROM {d.Table(typeof(VetoableSchemaRow))} WHERE {d.Name("Id")} = 1";
        var says = $"Vetoable schema is not at version {step.From}: nothing was changed.";
        return d.Kind switch
        {
            SqlKind.Postgres => $"DO $$ BEGIN IF ({read}) IS DISTINCT FROM {step.From} THEN RAISE EXCEPTION '{says}'; END IF; END $$;\n",
            SqlKind.SqlServer => $"IF ({read}) <> {step.From} THROW 50000, '{says}', 1;\n",
            _ => $"-- Check first: {read}; must say {step.From}.\n",
        };
    }

    internal static async Task<int?> ReadStampAsync(DbContext app, CancellationToken ct)
    {
        try { return await app.Set<VetoableSchemaRow>().AsNoTracking().Where(r => r.Id == 1).Select(r => (int?)r.Version).SingleOrDefaultAsync(ct); }
        catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException) { return null; } // no stamp table: before it existed
    }

    internal static bool Enabled(DbContext app) =>
        app.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider?.GetService(typeof(VetoableOptions)) is not VetoableOptions o
        || o.UpgradeTables;

    /// <summary>
    /// Brings the tables to this version, or says in plain words why they cannot be. Returns the steps this call ran (none when
    /// the tables were current, or another instance upgraded them first). <paramref name="heal"/>: also fill the rows an older
    /// instance wrote (the startup check does; the first use of the tables does not, so it adds no command of its own).
    /// </summary>
    internal static async Task<IReadOnlyList<(int From, int To)>> EnsureCurrentAsync(DbContext app, bool heal = false, CancellationToken ct = default)
    {
        if (ScriptRequested) throw new InvalidOperationException(ScriptModeText); // the script is printed, never the upgrade (ADR 0025 §6)
        var db = app.Database;
        var before = db.GetCommandTimeout();
        db.SetCommandTimeout(StepTimeout); // the stamp read waits for an instance that holds the lock, as the update does
        try { return await RunAllAsync(app, heal, ct); }
        finally { db.SetCommandTimeout(before); }
    }

    private static async Task<IReadOnlyList<(int From, int To)>> RunAllAsync(DbContext app, bool heal, CancellationToken ct)
    {
        var ran = new List<(int, int)>();
        while (true)
        {
            var found = await ReadStampAsync(app, ct);
            if (found == VetoableSchemaRow.Current)
            {
                if (heal && Enabled(app) && SqlDialect.For(app) is { } current) // rows an older instance wrote since: filled on the next start
                    try { foreach (var sql in UpgradeSteps.Heal(current)) await app.Database.ExecuteSqlRawAsync(sql, ct); }
                    catch (Exception ex) when (TransientFailures.IsRaceLost(ex)) // several instances starting together: the heal is best-effort, the next start tries again
                    {
                        var said = "Vetoable could not fill the rows an older instance wrote because another instance was doing the same; it will try again at the next start.";
                        if (app.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider?.GetService(typeof(VetoableHealth)) is VetoableHealth health) health.Note(said);
                    }
                await PackageTables.EnsureAsync(app, ct); // ADR 0026 §5.3: each component's own stamp, after the core's is current
                return ran;
            }
            if (found > VetoableSchemaRow.Current) throw new InvalidOperationException(Text(NewerText, found));
            if (found is null || found < UpgradeSteps.Oldest || UpgradeSteps.From(found.Value) is not { } step)
                throw new InvalidOperationException(Text(PreReleaseText, found));
            if (!Enabled(app)) throw new InvalidOperationException(Text(SwitchedOffText, found));
            var dialect = SqlDialect.For(app) ?? throw new InvalidOperationException($"Vetoable has no upgrade SQL for {app.Database.ProviderName}: " + Text(SwitchedOffText, found));
            if (BeforeStep.Value is { } arrive) await arrive(step.From);
            if (await RunStepAsync(app, dialect, step, ct)) ran.Add((step.From, step.To));
        }
    }

    /// <summary>One transaction: the stamp's compare-and-set first (it is the lock), the statements, then the end. False when another instance did it.</summary>
    private static async Task<bool> RunStepAsync(DbContext app, SqlDialect dialect, UpgradeStep step, CancellationToken ct)
    {
        var db = app.Database;
        // SQLite: the transaction begins deferred (EF has no simple way to ask for BEGIN IMMEDIATE), but its first statement is a
        // write, so it takes the write lock at once and a second instance waits for it (tested with two real instances).
        return await db.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.BeginTransactionAsync(ct);
            if (await db.ExecuteSqlRawAsync(Stamp(dialect, step), ct) != 1) { await tx.RollbackAsync(ct); return false; }
            foreach (var sql in step.Statements(dialect)) await db.ExecuteSqlRawAsync(sql, ct);
            if (BeforeEnd.Value is { } hook) await hook(step.From);
            await tx.CommitAsync(ct);
            return true;
        });
    }
}
