using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore;

internal enum RunPhase { Action, Store, Closed }

/// <summary>
/// One action run (ADR 0004 §3): one context, one connection, one transaction, one window. It is the AsyncLocal value the
/// guards check, so a continuation that outlives the run still carries it, sees it Closed and is refused.
/// </summary>
internal sealed class VetoableRun(DbContext context, string actionName)
{
    private static readonly AsyncLocal<VetoableRun?> CurrentRun = new();

    public static VetoableRun? Current => CurrentRun.Value;
    public DbContext Context { get; } = context;
    public DbConnection Connection { get; } = context.Database.GetDbConnection();
    public string ActionName { get; } = actionName;
    public RunPhase Phase { get; set; } = RunPhase.Action;

    /// <summary>Commands EF (or Vetoable itself) sent on this run; provider commands not in this set are refused.</summary>
    public ConcurrentDictionary<DbCommand, byte> EfCommands { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The command EF (or Vetoable) is sending right now ON THIS async flow (ADR 0004 §3, final review F2). A parallel task, a
    /// command interceptor's own connection or a cancelled query never inherits it, unlike a run-wide counter.
    /// </summary>
    private static readonly AsyncLocal<object?> SendingOnThisFlow = new();
    public static object? Sending { get => SendingOnThisFlow.Value; set => SendingOnThisFlow.Value = value; }

    /// <summary>Npgsql activities carry no command object: one provider command per EF command, consumed by the first.</summary>
    public int ProviderSlot;

    /// <summary>True while EF runs SaveChanges for this run (savepoints are EF's only there).</summary>
    public bool InSaveChanges { get; set; }

    /// <summary>Only the runner commits, rolls back or disposes the run's transaction (final review F1).</summary>
    public bool RunnerOwnsTransaction { get; set; }
    public bool TransactionLost { get; set; }

    /// <summary>SQLite: the action tried to commit the run's transaction itself (turned into a rollback by the commit hook).</summary>
    public bool CommitAttempted { get; set; }

    public bool SaveChangesFailed { get; set; }

    /// <summary>Hosts the action may read from over HTTP during this run (ADR 0012).</summary>
    public IReadOnlySet<string> HttpReadHosts { get; set; } = new HashSet<string>();

    /// <summary>
    /// The first call to another system that was refused - HTTP (ADR 0012), a connect or a name lookup (ADR 0018): one truth.
    /// An action that caught the refusal is still refused; the runner answers as soon as it is set, without the action.
    /// </summary>
    public TaskCompletionSource<string> NetworkRefused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string? Refusal => NetworkRefused.Task.IsCompleted ? NetworkRefused.Task.Result : null;

    /// <summary>
    /// EF is opening the run's own connection: its connects and lookups are the database's (ADR 0018 §3). Counted on the run, not
    /// on the flow: EF raises ConnectionOpening inside an async helper whose AsyncLocal changes do not reach the provider's open.
    /// </summary>
    public int OwnOpenings;
    public bool OpeningOwnConnection => Volatile.Read(ref OwnOpenings) > 0 && !HasTransaction;

    /// <summary>The run's transaction is begun: its connection cannot (re)open, so the own-database window is closed (ADR 0018 §11).</summary>
    public bool HasTransaction { get; set; }

    /// <summary>A declared HTTP read (AllowHttpRead) is in flight on this flow (ADR 0018 §4).</summary>
    private static readonly AsyncLocal<bool> HttpRead = new();
    public static bool InHttpRead { get => HttpRead.Value; set => HttpRead.Value = value; }

    /// <summary>The startup canary's run: a refused thread waits here and is let go after the check.</summary>
    public ManualResetEventSlim? CanaryGate { get; init; }

    private readonly object _late = new();
    private string? _lateRefusal;
    private Func<string, Task>? _failChange;

    /// <summary>A connect after the run closed (ADR 0018 §5): the change it produced, if it waits, is failed with this text.</summary>
    public void RefusedLate(string text)
    {
        Func<string, Task>? fail;
        lock (_late) { _lateRefusal ??= text; fail = _failChange; }
        if (fail is not null) Later(fail, text);
    }

    /// <summary>The change this dry run produced is stored: a late refusal (before or after) fails it.</summary>
    public void ChangeCreated(Func<string, Task> fail)
    {
        string? text;
        lock (_late) { _failChange = fail; text = _lateRefusal; }
        if (text is not null) Later(fail, text);
    }

    /// <summary>On a thread without this run: the failing writes must not carry it.</summary>
    private static void Later(Func<string, Task> fail, string text) =>
        ThreadPool.UnsafeQueueUserWorkItem(_ => { try { fail(text).GetAwaiter().GetResult(); } catch (Exception) { /* the change moved on */ } }, null);

    /// <summary>Runs one of Vetoable's own commands on the run's connection; the guard treats it like an EF command.</summary>
    public T Own<T>(DbCommand command, Func<T> execute)
    {
        EfCommands.TryAdd(command, 0);
        var previous = Sending;
        Sending = command;
        Interlocked.Exchange(ref ProviderSlot, 1);
        try { return execute(); }
        finally { Sending = previous; Interlocked.Exchange(ref ProviderSlot, 0); }
    }

    /// <summary>Armed by SavingChanges; the first SaveChanges command of that save captures the diff (ADR 0004 §1).</summary>
    public bool CapturePending { get; set; }
    public Action? CaptureAtFirstSaveCommand { get; set; }

    /// <summary>First thing a run does, before any scope, connection or transaction: no run inside a run (A25).</summary>
    public static void ThrowIfRunning()
    {
        if (CurrentRun.Value is { Phase: not RunPhase.Closed })
            throw new VetoableException("An action cannot propose or apply another change while it runs.");
    }

    private static readonly AsyncLocal<string?> StoreSql = new();

    /// <summary>
    /// The one raw statement Vetoable's store is about to send through the run's context (a chain's head, ADR 0029 §9). The guard lets
    /// exactly that text through and nothing else: raw SQL of the app, or of an interceptor that runs while the store saves, is refused as ever.
    /// </summary>
    internal static IDisposable AnnounceStoreCommand(string sql)
    {
        var before = StoreSql.Value;
        StoreSql.Value = sql;
        return new Announced(before);
    }

    internal static bool IsStoreCommand(string commandText) => StoreSql.Value is { } sql && string.Equals(sql, commandText, StringComparison.Ordinal);

    private sealed class Announced(string? before) : IDisposable
    {
        public void Dispose() => StoreSql.Value = before;
    }

    private static readonly AsyncLocal<bool> StoreWrites = new();

    /// <summary>
    /// On this flow Vetoable's store is writing its own rows through the run's context while the action runs: a package's action
    /// appending its own audit entry (<see cref="IVetoableAuditLog"/>). Set only by the store's code; an action cannot set it.
    /// </summary>
    internal static bool StoreIsWriting { get => StoreWrites.Value; set => StoreWrites.Value = value; }

    /// <summary>The store's own raw statement changed this many rows of <paramref name="type"/>'s table while the action ran: counted apart from the action's.</summary>
    internal static void NoteStoreRows(DbContext context, Type type, int rows)
    {
        if (rows > 0 && StoreIsWriting && Current is { Phase: RunPhase.Action } run && ReferenceEquals(run.Context, context)
            && context.Model.FindEntityType(type)?.GetTableName() is { } table)
            run.StoreRowsByTable[table] = run.StoreRowsByTable.GetValueOrDefault(table) + rows;
    }

    /// <summary>Rows the store itself wrote while the action ran, by the database's own count: not the action's, so not expected in its diff.</summary>
    public long StoreRowWrites => StoreRowsByTable.Values.Sum();

    /// <summary>The same by table: counted from the rows the store's own saves sent, never from the database's count over a window, so a trigger's row in the same window is still seen.</summary>
    public Dictionary<string, long> StoreRowsByTable { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// This save is the store's alone: it is writing, and every changed row is an audit entry, a chain's head or a suggestion's lock.
    /// Anything of the app's in the same save (an interceptor's row) makes it an ordinary save again, which refuses Vetoable's tables.
    /// </summary>
    public bool StoreOnlySave()
    {
        if (!StoreIsWriting) return false;
        var tracker = Context.ChangeTracker;
        var auto = tracker.AutoDetectChangesEnabled;
        tracker.AutoDetectChangesEnabled = false;
        try
        {
            return tracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                .All(e => e.State != EntityState.Deleted && e.Metadata.ClrType is var t && (t == typeof(AuditRow) || t == typeof(AuditHeadRow) || t == typeof(ChangeSetRow)));
        }
        finally { tracker.AutoDetectChangesEnabled = auto; }
    }

    /// <summary>
    /// For the calling async flow only: what follows is not the action's work (<see cref="RunBoundary"/>). Only once the action has
    /// ended and the store is writing: while the action runs, nothing leaves its run.
    /// </summary>
    internal static void LeaveAfterTheAction()
    {
        if (CurrentRun.Value is { Phase: RunPhase.Action }) throw new VetoableException("An action cannot step outside its own run.");
        CurrentRun.Value = null;
    }

    public static IDisposable Enter(VetoableRun run)
    {
        ThrowIfRunning();
        var previous = CurrentRun.Value;
        CurrentRun.Value = run;
        return new Exit(previous);
    }

    private sealed class Exit(VetoableRun? previous) : IDisposable
    {
        public void Dispose() => CurrentRun.Value = previous;
    }
}
