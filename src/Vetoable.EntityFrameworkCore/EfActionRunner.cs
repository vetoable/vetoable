using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Runs an action in a fresh DI scope inside one transaction of the app's DbContext.
/// Dry-run always rolls back (R6). Apply commits only if the fingerprint matches and the ChangeSet CAS succeeded (R3, R4).
/// </summary>
internal sealed class EfActionRunner<TContext>(IServiceScopeFactory scopes, ActionRegistry registry) : IDryRunner, IApplier
    where TContext : DbContext
{
    /// <summary>The run behind each draft, until the change it produced is stored (ADR 0018 §5: a late connect fails it).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Diff, VetoableRun> Runs = new();

    public async Task<Diff> DryRunAsync(ActionCall action, Principal actingAs, CancellationToken ct)
    {
        Diff? diff = null;
        VetoableRun? made = null;
        await RunAsync(action, actingAs, ExecutionMode.DryRun, [], [], (d, _, _) => { diff = d; return Task.FromResult(false); }, ct, run => made = run);
        if (made is not null) Runs.AddOrUpdate(diff!, made);
        return diff!;
    }

    public void Proposed(Diff diff, Guid changeSetId, Func<string, Task> fail)
    {
        if (Runs.TryGetValue(diff, out var run)) run.ChangeCreated(fail);
    }

    public async Task<ApplyOutcome> ApplyAsync(ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers, Func<Diff, CancellationToken, Task<bool>> recordAppliedInSameTransaction, CancellationToken ct) =>
        await ApplyAsync(action, actingAs, expectedFingerprint, replay, approvers, recordAppliedInSameTransaction, ct, _ => { });

    public Task<ApplyOutcome> ApplyAsync(ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers, Func<Diff, CancellationToken, Task<bool>> recordAppliedInSameTransaction, CancellationToken ct, Action<Diff> mismatch) =>
        ApplyAsync(null, [], action, actingAs, expectedFingerprint, replay, approvers, recordAppliedInSameTransaction, ct, mismatch);

    public Task<ApplyOutcome> ApplyAsync(Guid changeSetId, IReadOnlyList<string> approvedBy, ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers, Func<Diff, CancellationToken, Task<bool>> recordAppliedInSameTransaction, CancellationToken ct, Action<Diff> mismatch) =>
        ApplyAsync((Guid?)changeSetId, approvedBy, action, actingAs, expectedFingerprint, replay, approvers, recordAppliedInSameTransaction, ct, mismatch);

    private async Task<ApplyOutcome> ApplyAsync(Guid? changeSetId, IReadOnlyList<string> approvedBy, ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers, Func<Diff, CancellationToken, Task<bool>> recordAppliedInSameTransaction, CancellationToken ct, Action<Diff> mismatch)
    {
        var outcome = ApplyOutcome.FingerprintMismatch;
        await RunAsync(action, actingAs, ExecutionMode.Apply, replay, approvers, async (diff, ctx, capture) =>
        {
            if (!DiffFingerprint.Matches(diff, expectedFingerprint)) { mismatch(diff); return false; } // R3, by the version the approved fingerprint states; what moved, for the stale reason

            using (AmbientApply.Enter(ctx))
            {
                if (!await recordAppliedInSameTransaction(capture.WithRealKeys(capture.Unmasked(diff)), ct)) { outcome = ApplyOutcome.Conflict; return false; }
            }
            outcome = ApplyOutcome.Applied;
            return true;
        }, ct, changeSetId: changeSetId, approvedBy: approvedBy);
        return outcome;
    }

    /// <summary>
    /// Apply reads and writes at an isolation level that makes "the before the approver saw" still true when it is written
    /// (ADR 0004 §4): PostgreSQL REPEATABLE READ; SQL Server SNAPSHOT if the database allows it, else REPEATABLE READ;
    /// SQLite's write transaction already serialises.
    /// </summary>
    private static async Task<System.Data.IsolationLevel> ApplyIsolation(DbContext ctx, CancellationToken ct)
    {
        switch (ctx.Database.ProviderName)
        {
            case "Npgsql.EntityFrameworkCore.PostgreSQL":
                return System.Data.IsolationLevel.RepeatableRead;
            case "Microsoft.EntityFrameworkCore.SqlServer":
                var snapshot = await ctx.Database.SqlQueryRaw<int>("SELECT CAST(snapshot_isolation_state AS int) AS Value FROM sys.databases WHERE name = DB_NAME()")
                    .SingleAsync(ct);
                // REPEATABLE READ does not lock ranges: a row inserted meanwhile could be cascaded away unseen (final review F7).
                return snapshot == 1 ? System.Data.IsolationLevel.Snapshot : System.Data.IsolationLevel.Serializable;
            default:
                return System.Data.IsolationLevel.Serializable;
        }
    }

    private static VetoableException? Refusal(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is VetoableException v) return v;
        return null;
    }

    /// <summary>
    /// The whole run inside the context's execution strategy (B23): each attempt is a fresh scope, transaction, capture and tape.
    /// </summary>
    private async Task RunAsync(ActionCall action, Principal actingAs, ExecutionMode mode, IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers, Func<Diff, TContext, DiffCapture, Task<bool>> decideCommit, CancellationToken ct,
        Action<VetoableRun>? onRun = null, Guid? changeSetId = null, IReadOnlyList<string>? approvedBy = null)
    {
        RunGuard.EnsureSubscribed();
        VetoableRun.ThrowIfRunning();
        await using var strategyScope = scopes.CreateAsyncScope();
        NetGuard.EnsureListening(strategyScope.ServiceProvider.GetRequiredService<VetoableHealth>());
        NetGuard.ThrowIfExhausted(); // ADR 0018 §6: past the ceiling, no new run
        var first = strategyScope.ServiceProvider.GetRequiredService<TContext>();
        await VetoableTables.EnsureAsync(first, ct); // Vetoable's tables and the packages' (ADR 0026 §5.7): an action of a package may write its own before the first suggestion is stored
        await StartupCheck.EnsureAsync(first, strategyScope.ServiceProvider.GetRequiredService<DatabaseDeclarations>(),
            strategyScope.ServiceProvider.GetRequiredService<VetoableHealth>()); // catalog and canary, once per database
        var strategy = first.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () => await RunOnceAsync(action, actingAs, mode, replay, approvers, decideCommit, ct, onRun, changeSetId, approvedBy ?? []));
    }

    private async Task RunOnceAsync(ActionCall action, Principal actingAs, ExecutionMode mode, IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers, Func<Diff, TContext, DiffCapture, Task<bool>> decideCommit, CancellationToken ct,
        Action<VetoableRun>? onRun, Guid? changeSetId, IReadOnlyList<string> approvedBy)
    {
        var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var ctx = sp.GetRequiredService<TContext>();
        var exec = sp.GetRequiredService<VetoableExecutionContext>();
        exec.Mode = mode;
        exec.ActingAs = actingAs;
        if (mode == ExecutionMode.Apply) { exec.ChangeSetId = changeSetId; exec.ApprovedBy = approvedBy; } // only at apply; a dry run has none (ADR 0026 point 20)
        exec.Tape.AddRange(replay);

        var tx = mode == ExecutionMode.Apply
            ? await ctx.Database.BeginTransactionAsync(await ApplyIsolation(ctx, ct), ct)
            : await ctx.Database.BeginTransactionAsync(ct);
        var run = new VetoableRun(ctx, action.ActionName) { HttpReadHosts = sp.GetRequiredService<DatabaseDeclarations>().HttpReadHosts, HasTransaction = true };
        onRun?.Invoke(run);
        var capture = new DiffCapture { Volatile = sp.GetService<VolatileColumns>(), Stamped = sp.GetService<StampedColumns>() ?? StampedColumns.None };
        capture.Bind(ctx);
        exec.RefInRun = capture.Ref;
        exec.FieldInRun = capture.Field;
        capture.DisplayOf = sp.GetRequiredService<DisplayFields>().Of; // records' names for people (ADR 0019 §7)
        void OnSaving(object? s, SavingChangesEventArgs e) { run.CapturePending = true; run.InSaveChanges = true; }
        run.CaptureAtFirstSaveCommand = () => { if (!run.StoreOnlySave()) capture.Snapshot(ctx.ChangeTracker); }; // the store's own audit entry is no row of the change
        var rowScopes = sp.GetRequiredService<RowScopes>();
        var subject = RowScopes.SubjectOf(actingAs);
        // The one question of every write: is this row, as it was or as it is now, inside this person's row scope (ADR 0006)?
        bool InScope(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry e, Principal who, bool current)
        {
            var root = NestedFields.Root(e.Metadata); // an owned row is its owner's row
            var person = RowScopes.SubjectOf(who);
            object? Value(Microsoft.EntityFrameworkCore.Metadata.IProperty p) => current ? e.Property(p.Name).CurrentValue : e.Property(p.Name).OriginalValue;
            if (root.HasSharedClrType && rowScopes.Any) // no class of its own, in an app that scopes rows
            {
                // A join table: the rows at both of its ends, as for reading - and below its own scope too when one is declared, never instead.
                if (root.GetForeignKeys().Any()) { if (!RowScopeQueries.JoinRowInScope(ctx, root, Value, end => rowScopes.For(end, person))) return false; }
                // No ends and no scope: nothing to judge it by. Reading hides such a row; writing says what to declare.
                else if (!rowScopes.IsDeclared(root)) throw new VetoablePeopleOnlyException(RowScopes.NothingToJudgeBy(root.Name));
            }
            return rowScopes.For(root, person) is not { } filter
                   || RowScopeQueries.InScope(ctx, root, e.Metadata.FindPrimaryKey()!.Properties.Select(Value).ToArray(), filter);
        }
        // The same question for a row as it was saved in this run, by its key: a row without a class of its own is read back for the ends it now points at.
        bool SavedInScope(Microsoft.EntityFrameworkCore.Metadata.IEntityType type, object?[] key, Principal who)
        {
            if (type.HasSharedClrType && rowScopes.Any)
            {
                // Read back tracked, whatever the app set for its queries (a NoTracking context would hand back an object the tracker does not know).
                var tracking = ctx.ChangeTracker.QueryTrackingBehavior;
                ctx.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.TrackAll;
                try
                {
                    return RowScopeQueries.ByKey(ctx, type, key).Cast<object>().FirstOrDefault() is { } saved
                           && ctx.ChangeTracker.Entries().FirstOrDefault(x => ReferenceEquals(x.Entity, saved)) is { } entry && InScope(entry, who, current: true);
                }
                finally { ctx.ChangeTracker.QueryTrackingBehavior = tracking; }
            }
            return rowScopes.For(type, RowScopes.SubjectOf(who)) is not { } filter || RowScopeQueries.InScope(ctx, type, key, filter);
        }
        capture.BeforeImageAllowed = e => InScope(e, subject, current: false);
        void OnSaved(object? s, SavedChangesEventArgs e) { run.CapturePending = false; run.InSaveChanges = false; capture.AfterSave(); }
        void OnFailed(object? s, SaveChangesFailedEventArgs e) { run.CapturePending = false; run.InSaveChanges = false; run.SaveChangesFailed = true; }
        ctx.SavingChanges += OnSaving;
        ctx.SavedChanges += OnSaved;
        ctx.SaveChangesFailed += OnFailed;
        var commit = false;
        using var _ = VetoableRun.Enter(run); // the whole window, scope disposal included
        using var sqliteCommits = SqliteCommitGuard.Install(run); // K2
        var rowsBefore = FactCheck.RowsChanged(run);
        var rowsByTableBefore = FactCheck.RowsByTable(run); // PostgreSQL's per-transaction counters may hold earlier, unflushed work
        var schemaBefore = FactCheck.SchemaVersion(run);   // SQLite: DDL changes no rows (final review F4)
        try
        {
            try
            {
                // [RefersTo] arguments: the row must be in the subject's scope before the action reads it (ADR 0006).
                foreach (var (entity, key) in registry.References(action))
                    if (ctx.Model.FindEntityType(entity) is { } type && rowScopes.For(entity, subject) is { } filter
                        && !RowScopeQueries.InScope(ctx, type, RowScopeQueries.ParseKey(type, key), filter))
                        throw new VetoableException($"{entity.Name} {key} was not found.");
                // On a pool thread, never the runner's (ADR 0018 N5): a thread that tries to reach the network is parked forever,
                // and the runner answers as soon as that happens instead of waiting for it (N4).
                var work = Task.Run(async () =>
                {
                    try { await registry.InvokeAsync(sp, action, ct); }
                    catch (Exception ex) when (mode == ExecutionMode.DryRun && ActionFailedException.IsTheApps(ex) && !OwnTransaction.Is(ex, ctx, tx))
                    {
                        // An error of the app or its framework out of the action itself (ABP's EntityNotFoundException, a domain exception): people are
                        // told that it failed, never its text; the log has it. Anything else keeps its own way out (a store failure is not this).
                        sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Vetoable")
                            .LogError(ex, "{Action} failed with {Type} in a dry run.", action.ActionName, ex.GetType().Name);
                        throw new ActionFailedException(action.ActionName, ex);
                    }
                    await ctx.SaveChangesAsync(ct); // what the action tracked but did not save; DB constraints run in dry-run too
                }, CancellationToken.None);
                if (await Task.WhenAny(work, run.NetworkRefused.Task) != work) throw new VetoablePeopleOnlyException(await run.NetworkRefused.Task);
                await work;
            }
            catch (Exception) when (run.CommitAttempted) // SQLite refused the action's own COMMIT (K2): say why
            {
                throw new VetoablePeopleOnlyException($"{action.ActionName} tried to commit the run's transaction. Only Vetoable commits or rolls back.");
            }
            catch (Exception ex) when (OwnTransaction.Is(ex, ctx, tx)) // ADR 0019 §5: say what to change, not EF's text
            {
                throw OwnTransaction.Refusal(action.ActionName);
            }
            catch (DbUpdateException ex) when (Refusal(ex) is { } refusal)
            {
                throw refusal; // a Vetoable refusal raised inside EF's save is reported as itself, not as a database failure
            }
            finally
            {
                ctx.SavingChanges -= OnSaving;
                ctx.SavedChanges -= OnSaved;
                ctx.SaveChangesFailed -= OnFailed;
            }

            // The transaction must still be the run's, open and EF's current one: an action that committed or rolled it back
            // through the raw DbTransaction (no EF event) is caught here (writes it committed before are a written limit).
            if (!ReferenceEquals(ctx.Database.CurrentTransaction, tx)
                || Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(tx).Connection is null)
                throw new VetoablePeopleOnlyException($"{action.ActionName} ended the run's transaction. Only Vetoable commits or rolls back.");
            if (run.CommitAttempted) // SQLite: the commit hook turned it into a rollback (K2)
                throw new VetoablePeopleOnlyException($"{action.ActionName} tried to commit the run's transaction. Only Vetoable commits or rolls back.");
            if (schemaBefore is { } schema && FactCheck.SchemaVersion(run) != schema)
                throw new VetoablePeopleOnlyException($"{action.ActionName} changed the database schema. Actions may change data only through their DbContext and SaveChanges.");

            // A call to another system refused while the action ran stays refused even if the action caught it (ADR 0012, 0018).
            if (run.Refusal is { } refused) throw new VetoablePeopleOnlyException(refused);

            // A failed SaveChanges the action caught would leave rows in the diff that never happened (ADR 0004 §1).
            if (run.SaveChangesFailed)
                throw new VetoablePeopleOnlyException($"{action.ActionName} caught a database failure. Actions must not catch database failures; Vetoable retries whole runs.");

            // After-images: every row the change creates or changes stays inside the author's scope, and at apply inside every
            // approver's scope too (ADR 0006, E11 for rows the change creates).
            foreach (var (type, key) in capture.AfterImages())
                foreach (var who in approvers.Prepend(actingAs))
                    if (!SavedInScope(type, key, who))
                        throw new VetoablePeopleOnlyException($"{(type.HasSharedClrType ? type.Name : type.ClrType.Name)} would end up outside what {(who == actingAs ? "the author" : "an approver")} may see.");

            // Stamped fields (ADR 0028): not compared, so what they hold is checked instead - a time, a person or a token, never a value
            // an approver did not see. Its message is for people.
            var tapeNow = mode == ExecutionMode.DryRun ? exec.Tape : replay;
            var recorded = tapeNow.Where(t => t.StartsWith("t:", StringComparison.Ordinal))
                .Select(t => DateTimeOffset.TryParse(t[2..], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : (DateTimeOffset?)null)
                .OfType<DateTimeOffset>().ToList();
            var people = approvers.Prepend(actingAs).Append(ChangeSetService.SystemPrincipal).SelectMany(p => new[] { p.Subject.Id, p.Subject.DisplayName, p.Id })
                .Where(n => !string.IsNullOrEmpty(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (capture.VerifyStamps(new StampedColumns.Context(DateTimeOffset.UtcNow, recorded, people)) is { } stampWrong)
                throw new VetoablePeopleOnlyException(stampWrong);

            // Declared triggers on tables this change writes: shown to approvers, and their target tables are expected writes.
            var declarations = sp.GetRequiredService<DatabaseDeclarations>();
            var triggered = capture.RowWritesByTable.Keys.Where(declarations.TriggerSafe.ContainsKey).ToList();
            foreach (var table in triggered)
                exec.Effects.Add(("trigger", $"A trigger on {table} writes {string.Join(", ", declarations.TriggerSafe[table])}", "{}"));
            var triggerTargets = triggered.SelectMany(t => declarations.TriggerSafe[t]).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // The database says how many rows this transaction changed; it must be exactly what EF sent (ADR 0004 §3).
            if (triggerTargets.Count > 0 && FactCheck.RowsByTable(run) is { Count: > 0 } after)
            {
                var byTable = after.ToDictionary(t => t.Key, t => t.Value - rowsByTableBefore.GetValueOrDefault(t.Key), StringComparer.OrdinalIgnoreCase);
                foreach (var (table, actual) in byTable.Where(t => t.Value != 0 && !triggerTargets.Contains(t.Key)))
                    if (actual - run.StoreRowsByTable.GetValueOrDefault(table) != capture.RowWritesByTable.GetValueOrDefault(table)) // minus only the rows the store itself sent
                        throw new VetoablePeopleOnlyException($"{action.ActionName} changed {actual} rows of {table} but the change shows {capture.RowWritesByTable.GetValueOrDefault(table)}. Triggers, rules, cascades or raw SQL wrote rows that are not shown.");
            }
            else if (rowsBefore is { } before && FactCheck.RowsChanged(run) - before - run.StoreRowWrites is var changed && changed != capture.ExpectedRowWrites)
                throw new VetoablePeopleOnlyException(
                    $"{action.ActionName} changed {changed} rows in the database but the change shows {capture.ExpectedRowWrites}. Triggers, rules, cascades or raw SQL wrote rows that are not shown.");

            var tape = mode == ExecutionMode.DryRun ? exec.Tape : replay;
            run.CapturePending = false; // a save with nothing to send leaves the capture armed: never let the store trigger it
            run.Phase = RunPhase.Store; // the store may now write ChangeSet, audit and outbox through this context
            commit = await decideCommit(capture.ToDiff(capture.ResolveRefs(exec.Effects), tape), ctx, capture);
            run.RunnerOwnsTransaction = true;
            if (commit) await tx.CommitAsync(ct);
        }
        finally
        {
            run.RunnerOwnsTransaction = true;
            if (!commit && !run.TransactionLost && tx.GetDbTransaction().Connection is not null) await tx.RollbackAsync(CancellationToken.None);
            await tx.DisposeAsync();
            run.Phase = RunPhase.Closed; // from here every command that still carries the run is refused
            await scope.DisposeAsync();  // writes from Dispose (unit of work) are refused, not autocommitted
        }
    }
}
