using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.Frozen;

/// <summary>
/// Schema version 6, as the library created it before ADR 0029 (the audit entry's hash version): version 5 plus ChangeSets.IsTrial
/// and the Packages table. FROZEN, like the others in <see cref="FrozenSchemas"/>: the audit table has no HashVersion column.
/// </summary>
public sealed class Schema6Context(DbContextOptions<Schema6Context> options) : DbContext(options)
{
    public DbSet<ChangeSet6> ChangeSets => Set<ChangeSet6>();
    public DbSet<Schema4Row> Schema => Set<Schema4Row>();
    public DbSet<Record4> Records => Set<Record4>();
    public DbSet<Audit4> Audit => Set<Audit4>();
    public DbSet<Outbox4> Outbox => Set<Outbox4>();
    public DbSet<Question4> Questions => Set<Question4>();
    public DbSet<Package6> Packages => Set<Package6>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ChangeSet6>(e =>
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
        b.Entity<Package6>(e =>
        {
            e.ToTable("Packages", "vetoable");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(32).ValueGeneratedNever();
        });
        FrozenCommon.Configure(b);
    }
}

public sealed class ChangeSet6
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
    public bool IsTrial { get; set; }
}

public sealed class Package6 { public string Id { get; set; } = ""; public int Version { get; set; } }
