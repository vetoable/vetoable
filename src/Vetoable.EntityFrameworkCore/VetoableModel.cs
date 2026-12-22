using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore;

/// <summary>Vetoable tables live in the application's own DbContext so that apply is one transaction (R4).</summary>
public static class VetoableModelBuilderExtensions
{
    public const string Schema = "vetoable";

    /// <summary>
    /// Optional since ADR 0011: <c>AddVetoable&lt;TContext&gt;()</c> adds these entities itself. A host that calls it from
    /// OnModelCreating keeps working; the tables are then part of its migrations.
    /// </summary>
    public static ModelBuilder AddVetoable(this ModelBuilder b) => AddVetoable(b, excludeFromMigrations: false);

    internal static ModelBuilder AddVetoable(ModelBuilder b, bool excludeFromMigrations)
    {
        if (b.Model.FindEntityType(typeof(ChangeSetRow)) is not null) return b; // said twice: once is enough
        b.Entity<ChangeSetRow>(e =>
        {
            e.ToTable("ChangeSets", Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken(); // R5
            e.Property(x => x.Status).HasMaxLength(32);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => new { x.Status, x.ExpiresAtTicks });
            e.Property(x => x.AuthorId).HasMaxLength(256);
            e.Property(x => x.AuthorKind).HasMaxLength(16);
            e.HasIndex(x => new { x.Status, x.CreatedAtTicks }); // pages of a list (ADR 0015 §6)
            e.HasIndex(x => new { x.AuthorId, x.CreatedAtTicks }); // pages of "mine"
            e.Property(x => x.AgentId).HasMaxLength(256);
            e.Property(x => x.ActionName).HasMaxLength(256);
            e.HasIndex(x => new { x.ActionName, x.CreatedAtTicks }); // the review record: window + action (ADR 0024)
            e.HasIndex(x => new { x.AgentId, x.CreatedAtTicks }); // ... and agent
        });
        b.Entity<VetoableSchemaRow>(e =>
        {
            e.ToTable("Schema", Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            // Written with the tables (review B-3): by Vetoable's own create, or by the host's migrations when it maps the tables
            // itself. Not when the tables are left out of the host's migrations: its EnsureCreated would insert into a missing table.
            if (!excludeFromMigrations) e.HasData(new VetoableSchemaRow { Id = 1, Version = VetoableSchemaRow.Current });
        });
        b.Entity<ChangeSetRecordRow>(e =>
        {
            e.ToTable("ChangeSetRecords", Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Entity).HasMaxLength(RecordRef.MaxEntityLength);
            e.Property(x => x.Key).HasMaxLength(RecordRef.MaxKeyLength);
            e.HasIndex(x => new { x.Entity, x.Key }); // the record's changes (ADR 0016 §1)
            e.HasIndex(x => new { x.ChangeSetId, x.Entity, x.Key }).IsUnique(); // once per change
        });
        b.Entity<ChangeSetInstructionRow>(e =>
        {
            e.ToTable("ChangeSetInstructions", Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            e.HasKey(x => new { x.ChangeSetId, x.Source, x.InstructionId, x.Version });
            e.Property(x => x.ChangeSetId).ValueGeneratedNever();
            e.Property(x => x.Source).HasMaxLength(ChangeSetPageQuery.MaxInstructionSource);
            e.Property(x => x.InstructionId).HasMaxLength(ChangeSetPageQuery.MaxInstructionId);
            e.HasIndex(x => new { x.Source, x.InstructionId }); // the suggestions that used an instruction (ADR 0026 point 31)
        });
        b.Entity<AuditRow>(e =>
        {
            e.ToTable("Audit", Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            e.HasKey(x => x.Seq);
            e.Property(x => x.Seq).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.ChangeSetId, x.Seq }); // a chain in order, and its last hash under the lock (ADR 0023)
            e.HasIndex(x => x.AtTicks); // the log by time (ADR 0016 §4)
            e.HasIndex(x => x.ActorId);
            e.Property(x => x.ActorId).HasMaxLength(512);
            e.Property(x => x.HashVersion).HasDefaultValue(1); // an entry with no version said is version 1 (ADR 0029 §1)
        });
        b.Entity<AuditHeadRow>(e =>
        {
            e.ToTable("AuditHeads", Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            e.HasKey(x => x.ChainId);
            e.Property(x => x.ChainId).ValueGeneratedNever();
            // For a provider Vetoable has no SQL of its own for, the count is written through EF: as a concurrency token its update says
            // WHERE Entries = the value that was read, so a count is never written over another writer's. No column, no schema step.
            e.Property(x => x.Entries).IsConcurrencyToken();
            e.HasIndex(x => x.LastSeq); // read in the log's order by a verify
        });
        b.Entity<OutboxRow>(e =>
        {
            e.ToTable("Outbox", Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            // Compared in delivery queries: stored as UTC ticks so every provider (SQLite included) can compare them.
            e.Property(x => x.ClaimedUntilUtc).HasConversion(v => v.HasValue ? v.Value.UtcTicks : (long?)null, v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);
            e.Property(x => x.NextAttemptAtUtc).HasConversion(v => v.HasValue ? v.Value.UtcTicks : (long?)null, v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.DispatchedAtUtc);
        });
        b.Entity<PackageRow>(e =>
        {
            e.ToTable("Packages", Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(PackageRow.MaxId).ValueGeneratedNever();
        });
        b.Entity<QuestionRow>(e =>
        {
            e.ToTable("Questions", Schema, t => { if (excludeFromMigrations) t.ExcludeFromMigrations(); });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); // the client's id: idempotency (ADR 0023)
            e.HasIndex(x => new { x.ChangeSetId, x.Seq }).IsUnique(); // one place per question
            e.Property(x => x.AskedBy).HasMaxLength(256);
            e.Property(x => x.StatusAtAsk).HasMaxLength(32);
            e.Property(x => x.Text).HasMaxLength(QuestionRow.MaxText);
            e.Property(x => x.Model).HasMaxLength(256);
        });
        return b;
    }

    internal static bool IsVetoableEntity(Type t) => t == typeof(ChangeSetRow) || t == typeof(AuditRow) || t == typeof(OutboxRow) || t == typeof(VetoableSchemaRow)
        || t == typeof(ChangeSetRecordRow) || t == typeof(QuestionRow) || t == typeof(PackageRow) || t == typeof(AuditHeadRow) || t == typeof(ChangeSetInstructionRow);

    /// <summary>Marks an entity as Vetoable's own bookkeeping (the agent's conversations): never shown to agents or people.</summary>
    public const string InternalAnnotation = "Vetoable:Internal";

    internal static bool IsVetoableEntity(Microsoft.EntityFrameworkCore.Metadata.IReadOnlyEntityType t) =>
        IsVetoableEntity(t.ClrType) || t.FindAnnotation(InternalAnnotation) is not null;
}

public sealed class ChangeSetRow
{
    public Guid Id { get; set; }
    public long Version { get; set; }
    public string Status { get; set; } = "";
    public string Json { get; set; } = "";

    /// <summary>UTC ticks, so every provider can order and compare: when created, when it expires, when the sweeper should apply it.</summary>
    public long CreatedAtTicks { get; set; }
    public long ExpiresAtTicks { get; set; }

    /// <summary>
    /// Null: nothing applies it on its own. Zero or more: the sweeper applies it from that time (0: now; a time: the next attempt).
    /// Below zero: a runner is applying it and holds that apply until minus this value (<see cref="HeldUntil"/>, ADR 0032); every
    /// write of a new version puts the schedule back.
    /// </summary>
    public long? ApplyDueAtTicks { get; set; }

    /// <summary>The claim of one runner as the column holds it: minus the time it runs out.</summary>
    internal static long HeldUntil(DateTimeOffset untilUtc) => -untilUtc.UtcTicks;

    /// <summary>
    /// Whether the column is a claim that holds now: it has time left, and not more than a claim is believed for. Compared as
    /// numbers: a value no time can be made of (a row edited by hand, long.MinValue) is no claim, never an exception.
    /// </summary>
    internal static bool Holds(long? applyDueAtTicks, DateTimeOffset nowUtc) =>
        applyDueAtTicks is < 0 and > long.MinValue and var claim && -claim > nowUtc.UtcTicks && -claim - nowUtc.UtcTicks <= IApplyClaims.LongestHeld.Ticks;

    /// <summary>The column when nobody is applying the suggestion: when the sweeper should, or null when it should not.</summary>
    internal static long? Schedule(ChangeSet cs) => cs is { Status: ChangeSetStatus.Approved, ApplyRequested: true } ? (cs.NextAttemptAtUtc?.UtcTicks ?? 0) : null;

    /// <summary>The author's subject (the person an agent acted for, or the agent acting alone): the "mine" list (ADR 0015 §6).</summary>
    public string AuthorId { get; set; } = "";
    public string AuthorKind { get; set; } = "";

    /// <summary>The agent the suggestion was made through; null for a person's own change. Written at insert, never changed (ADR 0024).</summary>
    public string? AgentId { get; set; }
    public string ActionName { get; set; } = "";

    /// <summary>A trial suggestion (ADR 0026 §5.4): written at insert, never changed; the review record leaves it out unless asked.</summary>
    public bool IsTrial { get; set; }

    internal void Fill(ChangeSet cs)
    {
        AuthorId = cs.Author.Subject.Id;
        AuthorKind = cs.Author.Subject.Kind.ToString();
        AgentId = SuggestionCounts.AgentOf(cs);
        ActionName = cs.Action.ActionName;
        IsTrial = cs.IsTrial;
        CreatedAtTicks = cs.CreatedAtUtc.UtcTicks;
        ExpiresAtTicks = cs.ExpiresAtUtc.UtcTicks;
        ApplyDueAtTicks = Schedule(cs);
    }
}

/// <summary>
/// The version of Vetoable's tables, written when they are created and moved by the upgrade steps (ADR 0025): an older stamp
/// from 4 on is upgraded, a newer, pre-release or missing one stops with a plain message (review B-3).
/// </summary>
public sealed class VetoableSchemaRow
{
    /// <summary>Raised with every change to Vetoable's tables (1: sprint 6 E1 - AuthorId/AuthorKind, Schema; 2: E2 - ChangeSetRecords; 3: Audit.AtTicks; 4: Questions and the Audit (ChangeSetId, Seq) index, ADR 0023; 5: ChangeSets.AgentId and ActionName, ADR 0024; 6: ChangeSets.IsTrial and the Components table, ADR 0026; 7: Audit.HashVersion and the AuditHeads table, ADR 0029; 8: the ChangeSetInstructions table, ADR 0026 point 31). A bump adds a step to UpgradeSteps, a frozen snapshot of the version it leaves to the tests, and a line to the release notes (ADR 0025).</summary>
    public const int Current = 8;

    public int Id { get; set; }
    public int Version { get; set; }
}

/// <summary>The schema stamp of one component's tables (ADR 0026 §5.3): its own, so the core's stamp and steps stay untouched.</summary>
public sealed class PackageRow
{
    public const int MaxId = 32;

    public string Id { get; set; } = "";
    public int Version { get; set; }
}

/// <summary>A record a ChangeSet touches (ADR 0016 §1): written in the same write as the ChangeSet.</summary>
public sealed class ChangeSetRecordRow
{
    public long Id { get; set; }
    public Guid ChangeSetId { get; set; }
    public string Entity { get; set; } = "";
    public string Key { get; set; } = "";
}

/// <summary>
/// An instruction a suggestion's run used (ADR 0026 point 31): one row per <c>Origin.Instructions</c> entry, written in the write that inserts the
/// suggestion and never changed (Origin never changes). It lets a package list the suggestions that used an instruction.
/// </summary>
public sealed class ChangeSetInstructionRow
{
    public Guid ChangeSetId { get; set; }
    public string Source { get; set; } = "";
    public string InstructionId { get; set; } = "";
    public int Version { get; set; }
}

/// <summary>A question about a change set and its answer (ADR 0023): one row per turn.</summary>
public sealed class QuestionRow
{
    public const int MaxText = 1000;

    public Guid Id { get; set; }
    public Guid ChangeSetId { get; set; }
    public int Seq { get; set; }
    public string AskedBy { get; set; } = "";
    public long AskedAtTicks { get; set; }
    public string StatusAtAsk { get; set; } = "";
    public string Text { get; set; } = "";
    public string? AnswerText { get; set; }
    public string? AnswerError { get; set; }
    public string? Model { get; set; }
    /// <summary>Steps, reads and facts: written once with the answer, read only with it.</summary>
    public string? AnswerJson { get; set; }
}

public sealed class AuditRow
{
    public long Seq { get; set; }
    public Guid ChangeSetId { get; set; }
    public string Event { get; set; } = "";
    public string ActorId { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }

    /// <summary>AtUtc as UTC ticks: comparable on every provider, SQLite included.</summary>
    public long AtTicks { get; set; }
    public string PayloadJson { get; set; } = "";
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";

    /// <summary>The version of the rule the hash was taken by (ADR 0029 §1): 1 for every entry written before the column existed.</summary>
    public int HashVersion { get; set; } = 1;
}

/// <summary>
/// A chain's head, written with every append (ADR 0029 §9): how many entries the chain has and the Seq of its last one, so a
/// verify sees a chain whose last entries were removed, or that was removed whole.
/// </summary>
public sealed class AuditHeadRow
{
    public Guid ChainId { get; set; }
    public long Entries { get; set; }
    public long LastSeq { get; set; }
}

/// <summary>Effects to dispatch after commit; Id = ChangeSetId + index makes dispatch idempotent.</summary>
/// <summary>An effect or an event waiting for delivery (ADR 0005 §2).</summary>
public sealed class OutboxRow
{
    public const string EventKind = "event";

    public string Id { get; set; } = "";
    public Guid ChangeSetId { get; set; }
    public string Kind { get; set; } = "";
    public string Description { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public DateTimeOffset? DispatchedAtUtc { get; set; }

    /// <summary>The ChangeSet version this row belongs to.</summary>
    public long Version { get; set; }

    /// <summary>
    /// Delivery order within a ChangeSet (head-of-line): version × <see cref="PositionsPerVersion"/>, the event first, then its
    /// effects (D5). A change has at most <see cref="MaxEffects"/> effects, so a version's effects never reach the next version.
    /// </summary>
    public long Position { get; set; }

    public const long PositionsPerVersion = 1_000_000;
    public const int MaxEffects = 10_000;
    public string State { get; set; } = OutboxState.Pending;
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAtUtc { get; set; }
    public DateTimeOffset? ClaimedUntilUtc { get; set; }
    public string? LastError { get; set; }
}

public static class OutboxState
{
    public const string Pending = "Pending";
    public const string Done = "Done";
    public const string Poison = "Poison";
}
