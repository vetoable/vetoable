using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Vetoable.EntityFrameworkCore;

internal sealed class DatabaseDeclarations
{
    /// <summary>Table with a trigger → tables the trigger writes.</summary>
    public Dictionary<string, string[]> TriggerSafe { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool AcceptWeakGuard { get; set; }

    /// <summary>Hosts an action may READ from over HTTP (GET, HEAD) during a run; every other HTTP call is refused (ADR 0012).</summary>
    public HashSet<string> HttpReadHosts { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Says at startup what Vetoable found: notes as information, warnings as warnings (retro S4-17).</summary>
internal sealed class VetoableStartupLog(VetoableHealth health, IServiceProvider services) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken ct)
    {
        _ = services.GetService(typeof(IVetoableAuthorizer)); // the default authorizer says if approvers are missing
        if (Delivery.Off(services)) health.WarnOnce("delivery-off", Delivery.OffText + " Effect handlers are registered, but AddVetoableBackground is not (ADR 0021 §3).");
        var log = (services.GetService(typeof(Microsoft.Extensions.Logging.ILoggerFactory)) as Microsoft.Extensions.Logging.ILoggerFactory)
            ?.CreateLogger("Vetoable");
        if (log is null) return Task.CompletedTask;
        foreach (var n in health.Notes) Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(log, "{Note}", n);
        foreach (var w in health.Warnings.Concat(health.Advice)) Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log, "{Warning}", w);
        return Task.CompletedTask;
    }
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Once per database (ADR 0004 §5), before the first run: (1) the database catalog — triggers, rules, foreign-key actions the
/// model does not know, stored-procedure writes — and (2) the canary: the guards must really refuse raw commands here.
/// Anything not declared stops Vetoable with the full list of what to change.
/// </summary>
internal static class StartupCheck
{
    internal static readonly string[] BulkLibraries = ["EFCore.BulkExtensions", "EFCore.BulkExtensions.Core", "Z.EntityFramework.Extensions.EFCore", "linq2db.EntityFrameworkCore"];

    private static readonly ConcurrentDictionary<string, Lazy<Task>> Done = new();

    public static Task EnsureAsync(DbContext ctx, DatabaseDeclarations declarations, VetoableHealth health) =>
        Done.GetOrAdd($"{ctx.GetType().FullName}|{ctx.Database.GetConnectionString()}",
            _ => new Lazy<Task>(() => RunAsync(ctx, declarations, health))).Value;

    private static async Task RunAsync(DbContext ctx, DatabaseDeclarations declarations, VetoableHealth health)
    {
        await VetoableTables.EnsureAsync(ctx);
        var problems = new List<string>();
        var modelTables = ctx.Model.GetRelationalModel().Tables
            .Where(t => !t.EntityTypeMappings.Any(m => VetoableModelBuilderExtensions.IsVetoableEntity(m.TypeBase.ClrType)))
            .ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (table, trigger) in await Catalog.TriggersAsync(ctx))
        {
            if (!modelTables.ContainsKey(table)) continue;
            if (!declarations.TriggerSafe.ContainsKey(table))
                problems.Add($"trigger {trigger} on {table} (declare it with MarkTriggerSafe(\"{table}\", writes: ...))");
            else if (ctx.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
                problems.Add($"trigger {trigger} on {table}: SQLite cannot count the rows a declared trigger writes; not supported");
        }

        foreach (var (table, rule) in await Catalog.RulesAsync(ctx))
            if (modelTables.ContainsKey(table)) problems.Add($"rule {rule} on {table}");

        foreach (var fk in await Catalog.ForeignKeyActionsAsync(ctx))
        {
            if (!modelTables.TryGetValue(fk.Principal, out var principal)) continue;
            var known = modelTables.TryGetValue(fk.Dependent, out var dependent)
                && dependent.ForeignKeyConstraints.Any(c => c.PrincipalTable == principal
                    && c.MappedForeignKeys.Any(m => m.DeleteBehavior is DeleteBehavior.Cascade or DeleteBehavior.SetNull));
            if (!known) problems.Add($"foreign key {fk.Name} from {fk.Dependent} to {fk.Principal} with {fk.Action} that the model does not know");
        }

        // Bulk libraries write through bulk-copy APIs that raise no command event on SQL Server (matrix A14, final review F3).
        foreach (var name in BulkLibraries)
            if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == name))
                problems.Add($"{name} is loaded: it writes through bulk copy, which Vetoable cannot see on SQL Server");

        foreach (var type in ctx.Model.GetEntityTypes())
            if (type.GetInsertStoredProcedure() is not null || type.GetUpdateStoredProcedure() is not null || type.GetDeleteStoredProcedure() is not null)
                problems.Add($"{type.DisplayName()} is written through stored procedures");

        if (problems.Count > 0)
            throw new InvalidOperationException("Vetoable will not start: these database features change data that a change would not show. "
                                                + string.Join("; ", problems) + ".");

        await Canary.RunAsync(ctx, declarations, health);
    }
}

/// <summary>Proves the guards work in this exact setup instead of assuming it (ADR 0004 §5, matrix G2).</summary>
internal static class Canary
{
    public static Task RunAsync(DbContext ctx, DatabaseDeclarations declarations, VetoableHealth health) =>
        ctx.Database.CreateExecutionStrategy().ExecuteAsync(() => RunOnceAsync(ctx, declarations, health)); // A23

    private static async Task RunOnceAsync(DbContext ctx, DatabaseDeclarations declarations, VetoableHealth health)
    {
        // ADR 0018 §7: the network guard must refuse here, or nothing starts - there is no AcceptWeakGuard for it.
        if (NetworkNotRefused(ctx) is { } network)
            throw new InvalidOperationException($"Vetoable will not start: its network guard does not work in this setup: {network}. "
                + "An action could send email or messages during a dry run. Keep System.Net's event sources on (no EventSourceSupport=false, no trimming them away).");
        var weak = new List<string>();
        var hard = new List<string>(); // no AcceptWeakGuard for these (ADR 0018 §10)
        // Another connection to the same database is opened BEFORE the run (opening it inside would be refused as the network).
        DbConnection? other = null;
        if (ctx.Database.ProviderName != "Microsoft.EntityFrameworkCore.Sqlite")
        {
            other = DbProviderFactories.GetFactory(ctx.Database.GetDbConnection())!.CreateConnection()!;
            // Not pooled: the canary leaves no idle connection behind for an action to pick up without connecting (ADR 0018).
            var unpooled = new DbConnectionStringBuilder { ConnectionString = ctx.Database.GetConnectionString() };
            unpooled["Pooling"] = false;
            other.ConnectionString = unpooled.ConnectionString;
            await other.OpenAsync();
        }
        await ctx.Database.OpenConnectionAsync();
        try
        {
            await using var tx = await ctx.Database.BeginTransactionAsync();
            var run = new VetoableRun(ctx, "Vetoable's startup canary") { HasTransaction = true };
            using (VetoableRun.Enter(run))
            {
                if (ctx.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
                {
                    // SQLite has no command diagnostics: the fact check is the guard, so it must count a raw write here.
                    var before = FactCheck.RowsChanged(run);
                    Raw(ctx, run.Connection, "CREATE TEMP TABLE IF NOT EXISTS vetoable_canary (x int)", ownTx: true);
                    Raw(ctx, run.Connection, "INSERT INTO vetoable_canary VALUES (1)", ownTx: true);
                    if (FactCheck.RowsChanged(run) - before != 1) weak.Add("the SQLite fact check did not count a raw write");
                }
                else
                {
                    if (!Refused(() => Raw(ctx, run.Connection, "SELECT 1", ownTx: true))) weak.Add("a raw command on the run's own connection was not refused");
                    if (!Refused(() => Raw(ctx, other!, "SELECT 1", ownTx: false)))
                        weak.Add("a raw command on another connection was not refused");
                    // ADR 0018 §10: the same while an EF command of the run is in flight (an interceptor's own connection).
                    VetoableRun.Sending = run; Interlocked.Exchange(ref run.ProviderSlot, 1);
                    try
                    {
                        if (!Refused(() => Raw(ctx, other!, "SELECT 1", ownTx: false)))
                            hard.Add("a raw command on another connection during an EF command was not refused (this database provider does not say which connection is executing)");
                    }
                    finally { VetoableRun.Sending = null; Interlocked.Exchange(ref run.ProviderSlot, 0); }
                }
                // The HTTP guard hears HttpClient's diagnostics, which a host can switch off (review A-3).
                if (!HttpRefused()) weak.Add("a call to another system over HTTP was not refused (HttpClient's diagnostics are off: System.Net.Http.EnableActivityPropagation or DOTNET_SYSTEM_NET_HTTP_ENABLEACTIVITYPROPAGATION)");
            }
            await tx.RollbackAsync();
        }
        finally
        {
            await ctx.Database.CloseConnectionAsync();
            if (other is not null) await other.DisposeAsync();
        }

        health.CanaryRan();
        if (hard.Count > 0)
            throw new InvalidOperationException("Vetoable will not start: its database guard does not work in this setup: " + string.Join("; ", hard) + ".");
        if (weak.Count == 0) return;
        var message = "Vetoable's guard does not work in this setup: " + string.Join("; ", weak) + ".";
        if (!declarations.AcceptWeakGuard) throw new InvalidOperationException(message + " Remove what wraps or filters database commands, or call AcceptWeakGuard().");
        health.Warn(message);
    }

    /// <summary>
    /// A connect to Vetoable's own listener on 127.0.0.1 and a lookup of a name that never resolves, each inside a canary run:
    /// both must be refused (ADR 0018 §7). The canary's threads are let go after the check; null when both were refused.
    /// </summary>
    internal static string? NetworkNotRefused(DbContext ctx)
    {
        NetGuard.EnsureListening(null);
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var missing = new List<string>();
        foreach (var (what, probe) in new (string, Action)[]
                 {
                     ("a connection to 127.0.0.1 was not refused", () => { using var c = new System.Net.Sockets.TcpClient(); c.Connect(System.Net.IPAddress.Loopback, port); }),
                     ("a name lookup was not refused", () => System.Net.Dns.GetHostAddresses("vetoable-canary.invalid")),
                 })
        {
            using var gate = new ManualResetEventSlim(false);
            var run = new VetoableRun(ctx, "Vetoable's startup canary") { CanaryGate = gate };
            Task attempt;
            using (VetoableRun.Enter(run)) attempt = Task.Run(probe); // the probe carries the canary run
            var refused = run.NetworkRefused.Task.Wait(TimeSpan.FromSeconds(5));
            gate.Set();
            try { attempt.Wait(TimeSpan.FromSeconds(10)); } catch (AggregateException) { /* the lookup fails: .invalid never resolves */ }
            if (!refused) missing.Add(what);
        }
        return missing.Count == 0 ? null : string.Join("; ", missing);
    }

    private static void Raw(DbContext ctx, DbConnection conn, string sql, bool ownTx)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (ownTx) cmd.Transaction = ctx.Database.CurrentTransaction?.GetDbTransaction();
        cmd.ExecuteNonQuery();
    }

    /// <summary>A request that can never leave (its connect fails here): the guard must refuse it before that.</summary>
    private static bool HttpRefused()
    {
        using var probe = new HttpClient(new SocketsHttpHandler { ConnectCallback = (_, _) => throw new InvalidOperationException("the canary never connects") });
        try { probe.GetAsync("http://vetoable-canary.invalid/").GetAwaiter().GetResult(); return false; }
        catch (Exception ex)
        {
            for (Exception? e = ex; e is not null; e = e.InnerException) if (e is VetoableException) return true;
            return false;
        }
    }

    private static bool Refused(Action attempt)
    {
        try { attempt(); return false; }
        catch (VetoableException) { return true; }
        catch (Exception ex) when (ex.InnerException is VetoableException) { return true; }
    }
}
