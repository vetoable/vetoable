using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Vetoable.EntityFrameworkCore.Tests.Frozen;

/// <summary>
/// ADR 0025 §9: the schemas of older versions, FROZEN - each is a copy of the model as that version created it, with its own row
/// classes, so a later change to Vetoable's model can never change what an old database looks like in a test. The first one is
/// version 4 (the last before ChangeSets.AgentId and ActionName, ADR 0024). The next bump adds the snapshot of the version it
/// leaves: one class like <see cref="Schema4Context"/>, one case in <see cref="Versions"/> and in <see cref="ReplaceTablesAsync"/>.
/// The rows put into these shapes are frozen too (<see cref="FrozenRows"/>, ADR 0029 §10).
/// </summary>
public static class FrozenSchemas
{
    /// <summary>Every version that has a step to the next one: each must have a snapshot here (checked by a test).</summary>
    public static readonly int[] Versions = [4, 5, 6, 7];

    /// <summary>
    /// Rewrites Vetoable's tables in this database to the shape of <paramref name="version"/>: their rows are read, the tables are
    /// dropped and created again from the frozen model, the rows are written back (same audit Seq, same hashes) and the stamp says
    /// <paramref name="version"/>. The rows come from a real run of the current library; the shape does not.
    /// </summary>
    public static async Task ReplaceTablesAsync(int version, Action<DbContextOptionsBuilder> use)
    {
        switch (version)
        {
            case 4: await ReplaceAsync<Schema4Context, ChangeSet4>(version, o => new Schema4Context(o), c => c.ChangeSets, c => c.Schema, c => c.Records, c => c.Audit, c => c.Outbox, c => c.Questions, use); break;
            case 5: await ReplaceAsync<Schema5Context, ChangeSet5>(version, o => new Schema5Context(o), c => c.ChangeSets, c => c.Schema, c => c.Records, c => c.Audit, c => c.Outbox, c => c.Questions, use); break;
            case 6: await ReplaceAsync<Schema6Context, ChangeSet6>(version, o => new Schema6Context(o), c => c.ChangeSets, c => c.Schema, c => c.Records, c => c.Audit, c => c.Outbox, c => c.Questions, use); break;
            case 7: await ReplaceWithSeven(use); break;
            default: throw new NotSupportedException($"No frozen snapshot of schema version {version}.");
        }
    }

    /// <summary>
    /// Version 7 (ADR 0029) is the shape the library creates today minus the one table the step 7 to 8 makes (ChangeSetInstructions): the rows are the
    /// library's own, the stamp says 7, and that table is not there. A version 7 database must have exactly the tables, and the audit column, of ADR 0029.
    /// </summary>
    private static async Task ReplaceWithSeven(Action<DbContextOptionsBuilder> use)
    {
        var options = new DbContextOptionsBuilder();
        use(options);
        await using var db = new DbContext(options.Options);
        var helper = db.GetService<ISqlGenerationHelper>();
        await db.Database.ExecuteSqlRawAsync($"DROP TABLE {helper.DelimitIdentifier("ChangeSetInstructions", "vetoable")}");
        // What a version 7 database has: a head for every chain it holds (the rig's frozen rows are written without them).
        string T(string n) => helper.DelimitIdentifier(n, "vetoable");
        string C(string n) => helper.DelimitIdentifier(n);
        await db.Database.ExecuteSqlRawAsync($"DELETE FROM {T("AuditHeads")}");
        await db.Database.ExecuteSqlRawAsync($"INSERT INTO {T("AuditHeads")} ({C("ChainId")}, {C("Entries")}, {C("LastSeq")}) SELECT {C("ChangeSetId")}, COUNT(*), MAX({C("Seq")}) FROM {T("Audit")} GROUP BY {C("ChangeSetId")}");
        await db.Database.ExecuteSqlRawAsync($"UPDATE {helper.DelimitIdentifier("Schema", "vetoable")} SET {helper.DelimitIdentifier("Version")} = 7");
    }

    private static async Task ReplaceAsync<TContext, TChange>(int version, Func<DbContextOptions<TContext>, TContext> make, Func<TContext, DbSet<TChange>> changeSets,
        Func<TContext, DbSet<Schema4Row>> schema, Func<TContext, DbSet<Record4>> records, Func<TContext, DbSet<Audit4>> audit, Func<TContext, DbSet<Outbox4>> outbox,
        Func<TContext, DbSet<Question4>> questions, Action<DbContextOptionsBuilder> use) where TContext : DbContext where TChange : class
    {
        var options = new DbContextOptionsBuilder<TContext>();
        use(options);
        await using var db = make(options.Options);
        var changes = await changeSets(db).AsNoTracking().ToListAsync();
        var recs = await records(db).AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        var aud = await audit(db).AsNoTracking().OrderBy(a => a.Seq).ToListAsync();
        var box = await outbox(db).AsNoTracking().ToListAsync();
        var qs = await questions(db).AsNoTracking().ToListAsync();

        var helper = db.GetService<ISqlGenerationHelper>();
        foreach (var table in db.Model.GetEntityTypes())
            await db.Database.ExecuteSqlRawAsync($"DROP TABLE {helper.DelimitIdentifier(table.GetTableName()!, table.GetSchema())}");
        // Later versions' tables the old model does not know (ADR 0026: the Packages table of version 6).
        await db.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {helper.DelimitIdentifier("Packages", db.Model.GetEntityTypes().First().GetSchema())}");
        await db.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {helper.DelimitIdentifier("AuditHeads", db.Model.GetEntityTypes().First().GetSchema())}"); // version 7 (ADR 0029)
        await db.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {helper.DelimitIdentifier("ChangeSetInstructions", db.Model.GetEntityTypes().First().GetSchema())}"); // version 8 (ADR 0026 point 31)
        await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();

        schema(db).Add(new Schema4Row { Id = 1, Version = version });
        changeSets(db).AddRange(changes);
        outbox(db).AddRange(box);
        questions(db).AddRange(qs);
        await db.SaveChangesAsync();
        // The database numbers these itself: one at a time, in the old order, and the numbers must come out as they were.
        foreach (var row in recs) { var was = row.Id; row.Id = 0; records(db).Add(row); await db.SaveChangesAsync(); if (row.Id != was) throw new InvalidOperationException($"Record {was} came back as {row.Id}."); }
        foreach (var row in aud) { var was = row.Seq; row.Seq = 0; audit(db).Add(row); await db.SaveChangesAsync(); if (row.Seq != was) throw new InvalidOperationException($"Audit {was} came back as {row.Seq}."); }
    }
}

/// <summary>Schema version 4, as the library created it before ADR 0024 step 1 (the model of the commit before the review record).</summary>
public sealed class Schema4Context(DbContextOptions<Schema4Context> options) : DbContext(options)
{
    public DbSet<ChangeSet4> ChangeSets => Set<ChangeSet4>();
    public DbSet<Schema4Row> Schema => Set<Schema4Row>();
    public DbSet<Record4> Records => Set<Record4>();
    public DbSet<Audit4> Audit => Set<Audit4>();
    public DbSet<Outbox4> Outbox => Set<Outbox4>();
    public DbSet<Question4> Questions => Set<Question4>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        const string schema = "vetoable";
        b.Entity<ChangeSet4>(e =>
        {
            e.ToTable("ChangeSets", schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Status).HasMaxLength(32);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => new { x.Status, x.ExpiresAtTicks });
            e.Property(x => x.AuthorId).HasMaxLength(256);
            e.Property(x => x.AuthorKind).HasMaxLength(16);
            e.HasIndex(x => new { x.Status, x.CreatedAtTicks });
            e.HasIndex(x => new { x.AuthorId, x.CreatedAtTicks });
        });
        FrozenCommon.Configure(b);
    }
}

/// <summary>The tables that did not change between versions 4 and 5.</summary>
internal static class FrozenCommon
{
    public static void Configure(ModelBuilder b)
    {
        const string schema = "vetoable";
        b.Entity<Schema4Row>(e => { e.ToTable("Schema", schema); e.HasKey(x => x.Id); e.Property(x => x.Id).ValueGeneratedNever(); });
        b.Entity<Record4>(e =>
        {
            e.ToTable("ChangeSetRecords", schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.Entity).HasMaxLength(128);
            e.Property(x => x.Key).HasMaxLength(512);
            e.HasIndex(x => new { x.Entity, x.Key });
            e.HasIndex(x => new { x.ChangeSetId, x.Entity, x.Key }).IsUnique();
        });
        b.Entity<Audit4>(e =>
        {
            e.ToTable("Audit", schema);
            e.HasKey(x => x.Seq);
            e.Property(x => x.Seq).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.ChangeSetId, x.Seq });
            e.HasIndex(x => x.AtTicks);
            e.HasIndex(x => x.ActorId);
            e.Property(x => x.ActorId).HasMaxLength(512);
        });
        b.Entity<Outbox4>(e =>
        {
            e.ToTable("Outbox", schema);
            e.Property(x => x.ClaimedUntilUtc).HasConversion(v => v.HasValue ? v.Value.UtcTicks : (long?)null, v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);
            e.Property(x => x.NextAttemptAtUtc).HasConversion(v => v.HasValue ? v.Value.UtcTicks : (long?)null, v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.DispatchedAtUtc);
        });
        b.Entity<Question4>(e =>
        {
            e.ToTable("Questions", schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasIndex(x => new { x.ChangeSetId, x.Seq }).IsUnique();
            e.Property(x => x.AskedBy).HasMaxLength(256);
            e.Property(x => x.StatusAtAsk).HasMaxLength(32);
            e.Property(x => x.Text).HasMaxLength(1000);
            e.Property(x => x.Model).HasMaxLength(256);
        });
    }
}

/// <summary>Schema version 5, as the library created it before ADR 0026 (the trial mark and the Packages table): version 4 plus ChangeSets.AgentId and ActionName with their indexes.</summary>
public sealed class Schema5Context(DbContextOptions<Schema5Context> options) : DbContext(options)
{
    public DbSet<ChangeSet5> ChangeSets => Set<ChangeSet5>();
    public DbSet<Schema4Row> Schema => Set<Schema4Row>();
    public DbSet<Record4> Records => Set<Record4>();
    public DbSet<Audit4> Audit => Set<Audit4>();
    public DbSet<Outbox4> Outbox => Set<Outbox4>();
    public DbSet<Question4> Questions => Set<Question4>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ChangeSet5>(e =>
        {
            e.ToTable("ChangeSets", "vetoable");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Status).HasMaxLength(32);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => new { x.Status, x.ExpiresAtTicks });
            e.Property(x => x.AuthorId).HasMaxLength(256);
            e.Property(x => x.AuthorKind).HasMaxLength(16);
            e.HasIndex(x => new { x.Status, x.CreatedAtTicks });
            e.HasIndex(x => new { x.AuthorId, x.CreatedAtTicks });
            e.Property(x => x.AgentId).HasMaxLength(256);
            e.Property(x => x.ActionName).HasMaxLength(256);
            e.HasIndex(x => new { x.ActionName, x.CreatedAtTicks });
            e.HasIndex(x => new { x.AgentId, x.CreatedAtTicks });
        });
        FrozenCommon.Configure(b);
    }
}

public sealed class ChangeSet5
{
    public Guid Id { get; set; }
    public long Version { get; set; }
    public string Status { get; set; } = "";
    public string Json { get; set; } = "";
    public long CreatedAtTicks { get; set; }
    public long ExpiresAtTicks { get; set; }
    public long? ApplyDueAtTicks { get; set; }
    public string AuthorId { get; set; } = "";
    public string AuthorKind { get; set; } = "";
    public string? AgentId { get; set; }
    public string ActionName { get; set; } = "";
}

public sealed class ChangeSet4
{
    public Guid Id { get; set; }
    public long Version { get; set; }
    public string Status { get; set; } = "";
    public string Json { get; set; } = "";
    public long CreatedAtTicks { get; set; }
    public long ExpiresAtTicks { get; set; }
    public long? ApplyDueAtTicks { get; set; }
    public string AuthorId { get; set; } = "";
    public string AuthorKind { get; set; } = "";
}

public sealed class Schema4Row { public int Id { get; set; } public int Version { get; set; } }

public sealed class Record4 { public long Id { get; set; } public Guid ChangeSetId { get; set; } public string Entity { get; set; } = ""; public string Key { get; set; } = ""; }

public sealed class Audit4
{
    public long Seq { get; set; }
    public Guid ChangeSetId { get; set; }
    public string Event { get; set; } = "";
    public string ActorId { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
    public long AtTicks { get; set; }
    public string PayloadJson { get; set; } = "";
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}

public sealed class Outbox4
{
    public string Id { get; set; } = "";
    public Guid ChangeSetId { get; set; }
    public string Kind { get; set; } = "";
    public string Description { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public DateTimeOffset? DispatchedAtUtc { get; set; }
    public long Version { get; set; }
    public long Position { get; set; }
    public string State { get; set; } = "Pending";
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAtUtc { get; set; }
    public DateTimeOffset? ClaimedUntilUtc { get; set; }
    public string? LastError { get; set; }
}

public sealed class Question4
{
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
    public string? AnswerJson { get; set; }
}
