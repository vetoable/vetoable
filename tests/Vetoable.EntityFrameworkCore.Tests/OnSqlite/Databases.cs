using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

public enum Provider { Sqlite, Postgres, SqlServer }

/// <summary>
/// The SQLite side of tests/Vetoable.Matrix.Tests/Databases.cs, so the matrix's SQLite cases run in this fast project too
/// (the nightly mutation run cannot start the matrix's containers). A temporary file: several connections, real locking.
/// </summary>
public sealed class Databases
{
    public Action<DbContextOptionsBuilder> Fresh(Provider p, bool retryOnFailure = false)
    {
        if (p != Provider.Sqlite) throw new NotSupportedException("Only SQLite here; the other providers are in the matrix.");
        var path = Path.Combine(Path.GetTempPath(), $"{$"v{Guid.NewGuid():N}"[..20]}.db");
        return o => o.UseSqlite($"Data Source={path};Pooling=False");
    }

    public static Func<System.Data.Common.DbConnection> OtherConnection(Action<DbContextOptionsBuilder> use)
    {
        var b = new DbContextOptionsBuilder();
        use(b);
        var cs = b.Options.Extensions.OfType<Microsoft.EntityFrameworkCore.Infrastructure.RelationalOptionsExtension>().Single().ConnectionString!;
        return () => new Microsoft.Data.Sqlite.SqliteConnection(cs + ";Default Timeout=1");
    }

    public static readonly Provider[] Providers = [Provider.Sqlite];
    public static TheoryData<Provider> All => new(Providers);
}

[CollectionDefinition("sqlite-db")]
public sealed class SqliteDbCollection : ICollectionFixture<Databases>;

/// <summary>The client app of tests/Vetoable.Matrix.Tests/OneLineTests.cs: no attributes, no OnModelCreating call.</summary>
public sealed class Ticket
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    [DirectEdit]
    public string Status { get; set; } = "Open";
    public string Assignee { get; set; } = "";
}

public sealed class CleanDb(DbContextOptions<CleanDb> o) : DbContext(o)
{
    public DbSet<Ticket> Tickets => Set<Ticket>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Ticket>().Property(t => t.Id).ValueGeneratedNever();
}
