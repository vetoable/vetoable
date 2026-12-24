using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// ADR 0011 §2: Vetoable's entities join the app's model without OnModelCreating, excluded from the app's migrations.
/// </summary>
public sealed class VetoableModelCustomizer(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
{
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);
        VetoableModelBuilderExtensions.AddVetoable(modelBuilder, excludeFromMigrations: true);
        foreach (var component in PackageTables.Of(context.GetService<IDbContextOptions>())) PackageTables.AddModel(modelBuilder, component, excludeFromMigrations: true); // ADR 0026 §5.3
    }
}

/// <summary>
/// The model is cached per context type; with packages (ADR 0026 §5.7) it also depends on which are installed, so a host that builds
/// two service providers (a test, a multi-tenant host) never gets one's model for the other.
/// </summary>
internal sealed class VetoableModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies) : ModelCacheKeyFactory(dependencies)
{
    public override object Create(DbContext context, bool designTime) =>
        (base.Create(context, designTime), (context as PackageContext)?.Package.PackageId,
            string.Join(",", PackageTables.Of(context.GetService<IDbContextOptions>()).Select(p => p.PackageId + ":" + p.SchemaVersion)));
}

/// <summary>Only Vetoable's entities, on the app's own connection settings: creates the tables the app's migrations do not.</summary>
internal sealed class VetoableTablesContext(DbContextOptions options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder b) => b.AddVetoable();
}

/// <summary>Vetoable's tables exist before the first read or write, once per database (ADR 0011 §2).</summary>
internal static class VetoableTables
{
    private static readonly ConcurrentDictionary<string, Lazy<Task>> Done = new();

    public static Task EnsureAsync(DbContext app, CancellationToken ct = default)
    {
        if (VetoableUpgrade.ScriptRequested) throw new InvalidOperationException(VetoableUpgrade.ScriptModeText); // no table made, no step run
        var key = Key(app);
        var lazy = Done.GetOrAdd(key, _ => new Lazy<Task>(() => CreateIfMissingAsync(app)));
        return Remembered(key, lazy);
    }

    /// <summary>Which database this context uses, as remembered.</summary>
    internal static string Key(DbContext app)
    {
        var connection = app.Database.GetDbConnection();
        var text = app.Database.GetConnectionString() ?? connection.DataSource;
        // A private in-memory SQLite database is its connection: two of them share a connection string, not tables. A named
        // shared-cache one (Cache=Shared) is one database for every connection to that name: keyed by the name, else every new
        // connection - one per DbContext - would add an entry forever (the sandbox runs one such database per visitor).
        var privateMemory = text.Contains("memory", StringComparison.OrdinalIgnoreCase)
                            && !text.Replace(" ", "").Contains("cache=shared", StringComparison.OrdinalIgnoreCase);
        return $"{app.GetType().FullName}|{text}" + (privateMemory ? "|" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(connection) : "");
    }

    /// <summary>A failure is not remembered, even one that happens after the first caller returned: the next call tries again.</summary>
    private static async Task Remembered(string key, Lazy<Task> lazy)
    {
        try { await lazy.Value; }
        catch { Done.TryRemove(new KeyValuePair<string, Lazy<Task>>(key, lazy)); throw; }
    }

    private static async Task CreateIfMissingAsync(DbContext app)
    {
        if (await ExistsAsync(app)) { await CheckVersionAsync(app); return; } // components are brought current with the core
        // In a database without tables, Vetoable's would make the app's EnsureCreated think its schema is there (sprint 4 retro).
        if (!await app.GetService<IRelationalDatabaseCreator>().HasTablesAsync())
            throw new InvalidOperationException("The database has no tables yet: create the app's schema (Migrate or EnsureCreated) before Vetoable's first use.");
        // The app's provider and connection, copied option by option: Vetoable knows no provider by name.
        var builder = new DbContextOptionsBuilder<VetoableTablesContext>();
        foreach (var extension in app.GetService<IDbContextOptions>().Extensions)
            ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(extension);
        builder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCustomizer, RelationalModelCustomizer>();
        SaidOnce(builder, app);
        // An in-memory SQLite database lives in its one open connection: use the app's own then.
        var connection = app.Database.GetDbConnection();
        await using var tables = new VetoableTablesContext(builder.Options);
        if (connection.State == System.Data.ConnectionState.Open) tables.Database.SetDbConnection(connection);
        try { await tables.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(); }
        catch (Exception)
        {
            if (!await ExistsAsync(app)) throw; // else another instance created them first
        }
        await PackageTables.EnsureAsync(app); // a fresh database: the components' tables come with the core's
    }

    /// <summary>
    /// SQLite has no schemas, and the provider warns for every table that names one. The app's own model holds Vetoable's tables
    /// and has said so already: the context that only creates them (a second model of the same tables) does not say it again.
    /// Every other warning of that context stays.
    /// </summary>
    internal static void SaidOnce(DbContextOptionsBuilder builder, DbContext app)
    {
        if (app.Database.ProviderName != "Microsoft.EntityFrameworkCore.Sqlite") return; // the number is the provider's own
        builder.ConfigureWarnings(w => w.Ignore(SqliteSchemaIgnored));
    }

    /// <summary>SqliteEventId.SchemaConfiguredWarning, by its number: Vetoable has no reference to the SQLite provider.</summary>
    private static readonly Microsoft.Extensions.Logging.EventId SqliteSchemaIgnored =
        new(30000, "Microsoft.EntityFrameworkCore.Model.Validation.SchemaConfiguredWarning");

    /// <summary>
    /// When Vetoable's tables exist, their stamp must be this version's: an older one is upgraded (ADR 0025) unless the host
    /// switched that off, and a newer or pre-release one stops with a plain message (review B-3). Called at startup too
    /// (VetoableSchemaCheck), when the tables are already there. Returns the steps this call ran.
    /// </summary>
    internal static Task<IReadOnlyList<(int From, int To)>> CheckVersionAsync(DbContext app, CancellationToken ct = default, bool heal = false) =>
        VetoableUpgrade.EnsureCurrentAsync(app, heal, ct);

    /// <summary>Whether Vetoable's tables are there (without creating anything).</summary>
    internal static Task<bool> ArePresentAsync(DbContext app) => ExistsAsync(app);

    private static async Task<bool> ExistsAsync(DbContext app)
    {
        // Ask the catalog where the provider has one: no failing command in the app's log on every first start (retro S4-14).
        var table = app.Model.FindEntityType(typeof(ChangeSetRow))!;
        var (name, schema) = (table.GetTableName()!, table.GetSchema() ?? "");
        string? catalog = app.Database.ProviderName switch
        {
            "Microsoft.EntityFrameworkCore.Sqlite" => "SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name = {0}",
            "Npgsql.EntityFrameworkCore.PostgreSQL" => "SELECT COUNT(*)::int AS \"Value\" FROM information_schema.tables WHERE table_name = {0} AND table_schema = {1}",
            "Microsoft.EntityFrameworkCore.SqlServer" => "SELECT COUNT(*) AS [Value] FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = {0} AND TABLE_SCHEMA = {1}",
            _ => null,
        };
        if (catalog is not null)
            return await app.Database.SqlQueryRaw<int>(catalog, name, schema).SingleAsync() > 0;
        try { await app.Set<ChangeSetRow>().AsNoTracking().AnyAsync(); return true; }
        catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException) { return false; }
    }
}

/// <summary>
/// At startup: if Vetoable's tables are already in the database, their schema stamp must be this version's: an older one is
/// upgraded (ADR 0025), a newer or pre-release one stops the app with a plain message (review B-3). Tables not created yet are
/// left to the first use, except when a package is installed: then the core's and the packages' tables are made here (ADR 0026 point 18).
/// </summary>
internal sealed class VetoableSchemaCheck<TContext>(IServiceScopeFactory scopes) : Microsoft.Extensions.Hosting.IHostedService
    where TContext : DbContext
{
    public async Task StartAsync(CancellationToken ct)
    {
        if (VetoableDesignTime.IsActive || VetoableUpgrade.ScriptRequested) return; // no database at design time; the script service reads it
        await using var scope = scopes.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        bool present;
        try { present = await VetoableTables.ArePresentAsync(ctx); }
        catch (System.Data.Common.DbException) { return; } // the database is not reachable yet: the first use says why
        if (!present)
        {
            // ADR 0026 point 18: a package reads its own tables first (its page, a run's contributor), so with a package installed the core's tables
            // and the package's are made at host start, by the same call the first use makes (remembered per database: once, never twice). The app's
            // own schema must exist; without it, and without a package, nothing changes from before: the first use says what is missing.
            if (PackageTables.Of(ctx.GetService<IDbContextOptions>()).Count == 0) return;
            try { if (!await ctx.GetService<IRelationalDatabaseCreator>().HasTablesAsync(ct)) return; await VetoableTables.EnsureAsync(ctx, ct); }
            catch (System.Data.Common.DbException) { return; }
            return;
        }
        foreach (var (from, to) in await VetoableTables.CheckVersionAsync(ctx, ct, heal: true))
        {
            var said = $"Vetoable upgraded its tables from schema version {from} to {to}.";
            scope.ServiceProvider.GetService<VetoableHealth>()?.Note(said);
            if (scope.ServiceProvider.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Vetoable") is { } log)
                Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(log, "{Note}", said);
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Runs when VETOABLE_UPGRADE_SCRIPT names a file (ADR 0025 §6): writes the SQL of the pending steps there, changes nothing, and
/// stops the app. The CLI starts the app for this only: <c>vetoable upgrade --script</c>.
/// </summary>
internal sealed class VetoableUpgradeScriptService<TContext>(IServiceScopeFactory scopes, Microsoft.Extensions.Hosting.IHostApplicationLifetime lifetime)
    : Microsoft.Extensions.Hosting.IHostedService where TContext : DbContext
{
    public async Task StartAsync(CancellationToken ct)
    {
        if (VetoableDesignTime.IsActive || !VetoableUpgrade.ScriptRequested) return;
        var path = Environment.GetEnvironmentVariable(VetoableUpgrade.ScriptVariable)!;
        await using var scope = scopes.CreateAsyncScope();
        await File.WriteAllTextAsync(path, await VetoableUpgrade.ScriptAsync(scope.ServiceProvider.GetRequiredService<TContext>(), ct), ct);
        Console.WriteLine($"vetoable: the SQL of the pending upgrade is in {path}");
        lifetime.ApplicationStarted.Register(lifetime.StopApplication); // stopping while the server still starts would fail the run
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
