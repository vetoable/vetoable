using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore;

public enum ExecutionMode { Normal, DryRun, Apply }

/// <summary>Scoped per action run: what mode we are in and which effects were requested.</summary>
public sealed class VetoableExecutionContext(Func<DbContext>? appContext = null) : IVetoableOutbox
{
    public ExecutionMode Mode { get; internal set; } = ExecutionMode.Normal;
    /// <summary>
    /// Who the change is made for while a dry run or an apply runs: the person who asked, never the approver, the same in both; null outside a
    /// run. Use <c>.Subject</c> for the person behind an agent. The one public way to read it (ADR 0028 §5).
    /// </summary>
    public Principal? ActingAs { get; internal set; }

    /// <summary>
    /// The change set this run applies (ADR 0026 point 20). Null in a dry run, where the suggestion does not exist yet, and outside a run. Read only.
    /// Never write it into a row of the change: the dry run and the apply would write different rows and the change would end as stale (ADR 0018, 0021).
    /// </summary>
    public Guid? ChangeSetId { get; internal set; }

    /// <summary>The ids of the people whose approvals were counted, at apply; empty in a dry run. Read only. The same rule as <see cref="ChangeSetId"/>.</summary>
    public IReadOnlyList<string> ApprovedBy { get; internal set; } = [];
    public List<(string Kind, string Description, string PayloadJson)> Effects { get; } = new();

    /// <summary>Rows that effects refer to (ADR 0004 §7): resolved by the run's capture.</summary>
    internal Func<object, string>? RefInRun { get; set; }

    public string Ref(object row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Mode != ExecutionMode.Normal)
            return (RefInRun ?? throw new InvalidOperationException("IVetoableOutbox.Ref is not available in this run."))(row);
        var ctx = appContext?.Invoke() ?? throw new InvalidOperationException("IVetoableOutbox needs AddVetoable<TContext>() to work outside a run.");
        var entry = ctx.Entry(row);
        if (entry.State is EntityState.Detached or EntityState.Added)
            throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} is not a saved row of this context: outside a Vetoable run, save it before IVetoableOutbox.Ref.");
        var key = entry.Metadata.FindPrimaryKey()!.Properties.Select(p => entry.Property(p.Name)).ToList();
        if (key.Any(p => p.IsTemporary || p.CurrentValue is null))
            throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} has no key yet: outside a Vetoable run, save it before IVetoableOutbox.Ref.");
        return RecordKey.Join(key.Select(p => DiffCapture.Format(DiffCapture.Provider(p.Metadata, p.CurrentValue))).ToList());
    }

    internal Func<object, string, string>? FieldInRun { get; set; }

    /// <summary>
    /// Inside a run: a reference read at delivery (ADR 0016 §12). Outside (the app's own path, no one reviews the effect): the
    /// field's value now, formatted as diffs format it.
    /// </summary>
    public string Field(object row, string field)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(field);
        if (Mode != ExecutionMode.Normal)
            return (FieldInRun ?? throw new InvalidOperationException("IVetoableOutbox.Field is not available in this run."))(row, field);
        var ctx = appContext?.Invoke() ?? throw new InvalidOperationException("IVetoableOutbox needs AddVetoable<TContext>() to work outside a run.");
        var entry = ctx.Entry(row);
        var property = entry.Metadata.FindProperty(field) ?? throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} has no field {field}.");
        return DiffCapture.Text(property, entry.Property(field).CurrentValue) ?? "";
    }

    /// <summary>Values handed out in dry-run (recorded) or to hand out at apply (replayed), ADR 0002.</summary>
    internal List<string> Tape { get; } = new();
    internal int TapePosition;

    internal string NextValue(string kind, Func<string> produce)
    {
        lock (Tape) return Next(kind, produce); // parallel calls inside an action must not corrupt the tape (N13)
    }

    private string Next(string kind, Func<string> produce)
    {
        switch (Mode)
        {
            case ExecutionMode.DryRun:
                var v = produce();
                Tape.Add($"{kind}:{v}");
                return v;
            case ExecutionMode.Apply when TapePosition < Tape.Count && Tape[TapePosition].StartsWith(kind + ":", StringComparison.Ordinal):
                return Tape[TapePosition++][(kind.Length + 1)..];
            default:
                return produce(); // outside Vetoable, or the action asked for more/other values than in dry-run: the diff will show it
        }
    }

    /// <summary>
    /// Inside a run: a planned effect, shown to approvers and written only at apply. Outside (the app's own UI path, B21): an
    /// outbox row in the app's DbContext, saved by the app's SaveChanges in the app's transaction, delivered the same way.
    /// </summary>
    public void Enqueue(string kind, string description, string payloadJson = "{}")
    {
        if (Mode != ExecutionMode.Normal)
        {
            lock (Effects)
            {
                // Positions in the outbox leave room for this many effects per version (head-of-line order, final review 2).
                if (Effects.Count >= OutboxRow.MaxEffects)
                    throw new VetoableException($"A change may plan at most {OutboxRow.MaxEffects} effects.");
                Effects.Add((kind, description, payloadJson));
            }
            return;
        }
        var ctx = appContext?.Invoke() ?? throw new InvalidOperationException("IVetoableOutbox needs AddVetoable<TContext>() to work outside a run.");
        ctx.Set<OutboxRow>().Add(new OutboxRow { Id = $"app:{Guid.CreateVersion7():N}", ChangeSetId = Guid.Empty, Kind = kind, Description = description, PayloadJson = payloadJson });
    }
}

/// <summary>
/// The DbContext of the apply transaction currently in progress on this async flow. The store writes through it,
/// so the ChangeSet transition, the audit and the outbox commit together with the domain changes (R4).
/// </summary>
internal static class AmbientApply
{
    private static readonly AsyncLocal<DbContext?> Current = new();
    public static DbContext? Context => Current.Value;
    public static IDisposable Enter(DbContext ctx)
    {
        Current.Value = ctx;
        return new Exit();
    }
    private sealed class Exit : IDisposable { public void Dispose() => Current.Value = null; }
}
