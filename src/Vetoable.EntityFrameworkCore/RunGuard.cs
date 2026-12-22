using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// The transaction boundary, enforced before anything reaches the database (ADR 0004 §3). While a run is current on the async
/// flow: EF commands only from the run's own context and only SaveChanges, LINQ and value-generator reads; provider commands
/// (SqlClient, Npgsql) only if EF sent them - Dapper or raw ADO.NET on any connection, the run's own included, is refused;
/// nothing at all after the run is closed. No host configuration: EF diagnostics, the SqlClient diagnostic listener and
/// the Npgsql activity source.
/// </summary>
internal static class RunGuard
{
    private static int _subscribed;

    public static void EnsureSubscribed()
    {
        if (Interlocked.Exchange(ref _subscribed, 1) == 1) return;
        DiagnosticListener.AllListeners.Subscribe(new Observer<DiagnosticListener>(listener =>
        {
            if (listener.Name == DbLoggerCategory.Name)
                listener.Subscribe(new Observer<KeyValuePair<string, object?>>(OnEf));
            else if (listener.Name == "SqlClientDiagnosticListener")
                listener.Subscribe(new Observer<KeyValuePair<string, object?>>(OnSqlClient));
            else if (listener.Name == "HttpHandlerDiagnosticListener")
                listener.Subscribe(new Observer<KeyValuePair<string, object?>>(OnHttp));
        }));
        ActivitySource.AddActivityListener(new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.PropagationData,
            ActivityStarted = _ => OnProviderCommand(null),
        });
    }

    private static void OnEf(KeyValuePair<string, object?> e)
    {
        if (VetoableRun.Current is not { } run) return;
        if (e.Key == RelationalEventId.CommandExecuting.Name && e.Value is CommandEventData data)
        {
            if (run.Phase == RunPhase.Closed) throw Refused(run, "after the change was finished");
            if (run.TransactionLost) throw Refused(run, "after its transaction was disposed");
            // EF's HiLo/sequence value generators send their read without a context, on the context's own connection (C6).
            var ownSequenceRead = data.Context is null && ReferenceEquals(data.Connection, run.Connection) && IsSequenceRead(data.Command.CommandText);
            if (!ReferenceEquals(data.Context, run.Context) && !ownSequenceRead) throw Refused(run, "through another DbContext");
            // Npgsql's HiLo generator reports its sequence read as Unknown; commands a user sends through EF always carry a context.
            if (data.CommandSource is not (CommandSource.SaveChanges or CommandSource.LinqQuery or CommandSource.ValueGenerator)
                && !(ownSequenceRead && data.CommandSource == CommandSource.Unknown)
                && !(data.CommandSource == CommandSource.ExecuteSqlRaw && VetoableRun.IsStoreCommand(data.Command.CommandText))) // only the store's own count of a chain's head: the very statement it announced (ADR 0029 §9)
                throw Refused(run, $"with {data.CommandSource}; bulk operations, raw SQL and FromSql are not supported in actions");
            run.EfCommands.TryAdd(data.Command, 0);
            VetoableRun.Sending = data.Command;          // this flow only
            Interlocked.Exchange(ref run.ProviderSlot, 1); // one provider command for this EF command
            // After DetectChanges and every SaveChangesInterceptor, before anything reaches the database.
            if (data.CommandSource == CommandSource.SaveChanges && run.CapturePending)
            {
                run.CapturePending = false;
                run.CaptureAtFirstSaveCommand?.Invoke();
                VetoableRun.Sending = data.Command; // the capture's own reads ended theirs
                Interlocked.Exchange(ref run.ProviderSlot, 1);
            }
        }
        else if ((e.Key == RelationalEventId.CommandExecuted.Name || e.Key == RelationalEventId.CommandError.Name || e.Key == RelationalEventId.CommandCanceled.Name)
                 && e.Value is CommandEventData done && (ReferenceEquals(done.Context, run.Context) || done.Context is null && ReferenceEquals(done.Connection, run.Connection)))
        {
            VetoableRun.Sending = null;
            Interlocked.Exchange(ref run.ProviderSlot, 0);
        }
        else if (e.Value is ConnectionEventData conn && ReferenceEquals(conn.Context, run.Context))
        {
            // The run's own database (ADR 0018 §3): connects and lookups while EF opens THIS context's connection, on this flow.
            if (e.Key == RelationalEventId.ConnectionOpening.Name) Interlocked.Increment(ref run.OwnOpenings);
            else if ((e.Key == RelationalEventId.ConnectionOpened.Name || e.Key == RelationalEventId.ConnectionError.Name)
                     && Interlocked.Decrement(ref run.OwnOpenings) < 0) Interlocked.Exchange(ref run.OwnOpenings, 0);
        }
        else if (e.Value is TransactionEventData tx && ReferenceEquals(tx.Context, run.Context))
        {
            OnTransaction(run, e.Key);
        }
    }

    /// <summary>
    /// Transaction control belongs to the runner (final review F1): an action that commits, rolls back, disposes, replaces or
    /// starts a transaction, or makes savepoints outside SaveChanges, is refused before EF does it. EF's own savepoints inside
    /// SaveChanges and the runner's commit/rollback are marked on this flow so their provider commands pass.
    /// </summary>
    private static void OnTransaction(VetoableRun run, string key)
    {
        if (key == RelationalEventId.TransactionCommitting.Name || key == RelationalEventId.TransactionRollingBack.Name
            || key == RelationalEventId.TransactionStarting.Name || key == RelationalEventId.TransactionUsed.Name)
        {
            if (!run.RunnerOwnsTransaction) throw Refused(run, "to control its transaction (commit, rollback or a new transaction)");
            VetoableRun.Sending = TransactionOp; Interlocked.Exchange(ref run.ProviderSlot, 1);
        }
        else if (key == RelationalEventId.CreatingTransactionSavepoint.Name || key == RelationalEventId.ReleasingTransactionSavepoint.Name
                 || key == RelationalEventId.RollingBackToTransactionSavepoint.Name)
        {
            if (run.Phase == RunPhase.Action && !run.InSaveChanges && !run.RunnerOwnsTransaction) throw Refused(run, "to control savepoints of its transaction");
            VetoableRun.Sending = TransactionOp; Interlocked.Exchange(ref run.ProviderSlot, 1);
        }
        else if (key == RelationalEventId.TransactionDisposed.Name && !run.RunnerOwnsTransaction)
        {
            run.TransactionLost = true; // every later command of this run is refused: it would autocommit
            throw Refused(run, "to dispose its transaction");
        }
        else if (TransactionDone.Contains(key))
        {
            VetoableRun.Sending = null; Interlocked.Exchange(ref run.ProviderSlot, 0);
        }
    }

    private static readonly object TransactionOp = new();

    /// <summary>EF's HiLo/sequence generators read the next value; nothing else may run without a context (final review 2, K6).</summary>
    // One identifier as EF quotes it: [x], "x" (doubled closers inside) or a bare word; optionally schema-qualified.
    private const string Ident = """(?:\[(?:[^\]]|\]\])+\]|"(?:[^"]|"")+"|\w+)""";
    private const string Name = Ident + "(?:\\." + Ident + ")?";

    /// The whole text must be one sequence read, as EF writes it, for any valid sequence name (final reviews 3 and 4, K6b, K6c).
    internal static bool IsSequenceRead(string sql) => SequenceRead.IsMatch(sql);

    private static readonly System.Text.RegularExpressions.Regex SequenceRead = new(
        """^\s*SELECT\s+(?:NEXT\s+VALUE\s+FOR\s+""" + Name + """|nextval\('(?:[^'\\]|'')+'\))\s*;?\s*$""",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// While EF does transaction work, only ONE transaction-control statement passes on SqlClient, matched as a whole: a batch
    /// that starts with one and then writes is refused (final reviews 3 and 4, T2, T2c).
    /// </summary>
    internal static bool IsTransactionControl(string sql) => TransactionControl.IsMatch(sql);

    // EF on SqlClient sends only savepoint statements as text; commit and rollback go through SqlTransaction (final review 5, T2d).
    private static readonly System.Text.RegularExpressions.Regex TransactionControl = new(
        """^\s*(?:SAVE|ROLLBACK)\s+TRAN(?:SACTION)?\s+""" + Ident + """\s*;?\s*$""",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // EventId.Name is nullable in its type; EF names every one of these. A missing name would match nothing, so it is left out.
    private static readonly HashSet<string> TransactionDone = new[]
    {
        RelationalEventId.CreatedTransactionSavepoint, RelationalEventId.ReleasedTransactionSavepoint,
        RelationalEventId.RolledBackToTransactionSavepoint, RelationalEventId.TransactionCommitted,
        RelationalEventId.TransactionRolledBack, RelationalEventId.TransactionStarted, RelationalEventId.TransactionError,
    }.Select(e => e.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private static void OnSqlClient(KeyValuePair<string, object?> e)
    {
        if (!e.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal)) return;
        OnProviderCommand(e.Value?.GetType().GetProperty("Command")?.GetValue(e.Value) as DbCommand);
    }

    /// <summary>A provider command on the run's flow that EF did not send for this run is refused before it is sent.</summary>
    private static void OnProviderCommand(DbCommand? command)
    {
        if (VetoableRun.Current is not { } run) return;
        if (run.Phase == RunPhase.Closed) throw Refused(run, "after the change was finished");
        if (command is null && run.OpeningOwnConnection) return; // Npgsql reports opening the run's own connection as an activity (ADR 0018 §3)
        // SqlClient carries the command: it must be one EF or Vetoable registered, sent on this flow (or EF's own
        // transaction command). Npgsql does not: it may use this flow's one slot, opened by EF for its command.
        var sending = VetoableRun.Sending;
        var ours = command is not null
            ? sending is not null && ReferenceEquals(command.Connection, run.Connection) // per flow AND per connection (K3)
              && (run.EfCommands.ContainsKey(command) && ReferenceEquals(sending, command)
                  || ReferenceEquals(sending, TransactionOp) && IsTransactionControl(command.CommandText))
            : NpgsqlCommandIsOurs(run, sending);
        if (!ours) throw Refused(run, "outside EF (raw ADO.NET or Dapper)");
    }

    /// <summary>
    /// ADR 0012: an action's HTTP call happens in the dry run too, before anyone approved, and again at apply. Calls to other
    /// systems go through IVetoableOutbox; reads (GET, HEAD) only from hosts the app declares. Raised before the request leaves.
    /// </summary>
    private static void OnHttp(KeyValuePair<string, object?> e)
    {
        if (VetoableRun.Current is not { } run || run.Phase != RunPhase.Action) return;
        if (e.Key == "System.Net.Http.HttpRequestOut.Stop") { VetoableRun.InHttpRead = false; return; }
        if (e.Key is not ("System.Net.Http.HttpRequestOut.Start" or "System.Net.Http.Request")) return;
        if (run.OpeningOwnConnection) return; // a token fetched while the run's own database opens (Entra, ADR 0018 §3)
        if (e.Value?.GetType().GetProperty("Request")?.GetValue(e.Value) is not HttpRequestMessage request) return;
        var host = request.RequestUri?.Host ?? "";
        var read = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head;
        if (read && run.HttpReadHosts.Contains(host)) { VetoableRun.InHttpRead = true; return; } // its connect is the read's (ADR 0018 §4)
        var why = $"{run.ActionName} tried to call {request.Method} {host} over HTTP during a change. Calls to other systems go through IVetoableOutbox (they run only after approval); "
                  + (read ? $"to read from {host}, declare it with AllowHttpRead(\"{host}\")." : "a write to another system is never made from a dry run.");
        run.NetworkRefused.TrySetResult(why);
        throw new VetoablePeopleOnlyException(why);
    }

    /// <summary>
    /// ADR 0018 §10: this flow's Sending marker, the run's connection executing, and the EF command's slot still free. EF's own
    /// command that finds its slot taken means a command on another connection slipped in between (a deliberate race): the run
    /// fails and the health says so - what it wrote may be outside the run.
    /// </summary>
    private static bool NpgsqlCommandIsOurs(VetoableRun run, object? sending)
    {
        if (sending is null || !RunConnectionExecuting(run)) return false;
        if (Interlocked.Exchange(ref run.ProviderSlot, 0) == 1) return true;
        var text = $"{run.ActionName}: a command on another connection ran during this EF command and may have written outside the run.";
        NetGuard.Health?.Warn(text + " Check what the action's own code sends to the database.");
        throw new VetoablePeopleOnlyException(text);
    }

    /// <summary>
    /// Npgsql's command activity carries no command (ADR 0018 §10): it is the run's only if the run's own connection is executing
    /// as it starts. A raw command on another connection - pooled, during an EF command - finds the run's connection idle.
    /// A provider without FullState cannot be told apart: the canary finds that and stops the app.
    /// </summary>
    private static bool RunConnectionExecuting(VetoableRun run) =>
        BlindForTests || FullState(run.Connection.GetType()) is not { } state
        || ((System.Data.ConnectionState)state.GetValue(run.Connection)!).HasFlag(System.Data.ConnectionState.Executing);

    /// <summary>Tests stand in for a provider that does not say which connection executes: the canary must stop the app.</summary>
    internal static bool BlindForTests { get; set; }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, System.Reflection.PropertyInfo?> FullStates = new();
    private static System.Reflection.PropertyInfo? FullState(Type connection) =>
        FullStates.GetOrAdd(connection, t => t.GetProperty("FullState") is { PropertyType: var type } p && type == typeof(System.Data.ConnectionState) ? p : null);

    public static VetoableException Refused(VetoableRun run, string how) =>
        new VetoablePeopleOnlyException($"{run.ActionName} tried to use the database {how}. Actions may change data only through their DbContext and SaveChanges.");

    private sealed class Observer<T>(Action<T> next) : IObserver<T>
    {
        public void OnNext(T value) => next(value);
        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }
}
