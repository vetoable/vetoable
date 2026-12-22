using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>The app's own DbContext, of the registered type, without a generic argument: a package takes this and needs no <c>TContext</c> (ADR 0026 §5.8).</summary>
public interface IVetoableDb
{
    DbContext Context { get; }
}

/// <summary>
/// How a package writes its own entries into the audit chain (ADR 0026 §5.8): in the caller's transaction, with the caller's own
/// SaveChanges, so the package's row and its entry are written together or not at all.
/// </summary>
public interface IVetoableAuditLog
{
    /// <summary>
    /// Appends the entry to the chain of <see cref="PackageAuditDraft.SubjectId"/>, hashed like every entry, and saves what the context
    /// holds. The caller must have written the subject's row in the same transaction first (an insert, or an update that locks it), so two
    /// writers of one subject take turns and the chain does not fork. The event must start with a registered package's id and a dot, the payload is
    /// at most <see cref="PackageAudit.MaxPayload"/> characters of JSON, and the entry moves no version of a change set.
    /// </summary>
    Task AppendAsync(DbContext context, PackageAuditDraft entry, CancellationToken ct = default);
}

internal sealed class VetoableDb<TContext>(TContext context) : IVetoableDb where TContext : DbContext
{
    public DbContext Context => context;
}

internal sealed class EfAuditLog(IEnumerable<IVetoablePackage> packages, IVetoableClock? clock = null) : IVetoableAuditLog
{
    public async Task AppendAsync(DbContext context, PackageAuditDraft e, CancellationToken ct = default)
    {
        var package = PackageAudit.PackageOf(e.Event);
        if (package is null || packages.All(p => p.PackageId != package))
            throw new VetoableException($"The event '{e.Event}' must start with the id of a registered package and a dot.");
        if (!VetoablePackageRules.IsValidName(e.Event[(package.Length + 1)..])) throw new VetoableException($"The event name '{e.Event}' is letters and digits after the dot.");
        if (e.SubjectId == Guid.Empty) throw new VetoableException("An entry needs a subject.");
        if (e.PayloadJson.Length > PackageAudit.MaxPayload) throw new VetoableException($"An entry's payload is at most {PackageAudit.MaxPayload} characters.");
        using (JsonDocument.Parse(e.PayloadJson)) { }
        // Called by a package's action from inside its own run (dry run or apply): what the action itself has pending is saved first,
        // shown in the change as ever; the entry and its head are then the store's rows, counted apart from the action's (ADR 0029 §9).
        var run = VetoableRun.Current is { Phase: RunPhase.Action } current && ReferenceEquals(current.Context, context) ? current : null;
        if (run is not null)
        {
            await context.SaveChangesAsync(ct);
            VetoableRun.StoreIsWriting = true; // this flow, until this method returns
        }
        // Count only the rows the store's own saves send (each save's changed entries), and only while this method runs.
        void Tally(object? sender, SavingChangesEventArgs args)
        {
            foreach (var entry in context.ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
                if (entry.Metadata.GetTableName() is { } table) run!.StoreRowsByTable[table] = run.StoreRowsByTable.GetValueOrDefault(table) + 1;
        }
        if (run is not null) context.SavingChanges += Tally;
        // When the subject is a change set its row is locked (version unchanged), like a question's entry: appends to one chain take turns.
        var id = e.SubjectId;
        if (await context.Set<ChangeSetRow>().SingleOrDefaultAsync(r => r.Id == id, ct) is { } change)
            context.Entry(change).Property(r => r.Version).IsModified = true;
        var at = e.AtUtc ?? clock?.UtcNow ?? DateTimeOffset.UtcNow;
        async Task Append()
        {
            await EfChangeSetStore<DbContext>.AppendAuditAsync(context, new AuditDraft(id, e.Event, e.Actor, at, e.PayloadJson), ct);
            await context.SaveChangesAsync(ct);
        }
        try
        {
            if (context.Database.CurrentTransaction is not null) { await Append(); return; }
            // No transaction of the caller's: the entry and its chain's head must still be one write, so one is opened here (ADR 0029 §9).
            await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await context.Database.BeginTransactionAsync(ct);
                await Append();
                await tx.CommitAsync(ct);
            });
        }
        finally { if (run is not null) context.SavingChanges -= Tally; }
    }
}
