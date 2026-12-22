using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace Vetoable.Matrix.Tests;

public enum Provider { Sqlite, Postgres, SqlServer }

/// <summary>
/// One PostgreSQL 17 and one SQL Server 2022 container per test run; every test gets its own fresh database on them.
/// SQLite gets a private in-memory database kept alive by one connection.
/// </summary>
public sealed class Databases : IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder().WithImage("postgres:17").Build();
    private readonly MsSqlContainer _ms = new MsSqlBuilder().WithImage("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public Task InitializeAsync() => Task.WhenAll(_pg.StartAsync(), _ms.StartAsync());
    public async Task DisposeAsync() { await _pg.DisposeAsync(); await _ms.DisposeAsync(); }

    /// <summary>Options for a fresh database of this provider. The caller creates it (EnsureCreated) and drops it.</summary>
    public Action<DbContextOptionsBuilder> Fresh(Provider p, bool retryOnFailure = false)
    {
        var name = $"v{Guid.NewGuid():N}"[..20];
        return p switch
        {
            Provider.Postgres => o => o.UseNpgsql(new Npgsql.NpgsqlConnectionStringBuilder(_pg.GetConnectionString()) { Database = name }.ConnectionString,
                n => { if (retryOnFailure) n.EnableRetryOnFailure(); }),
            Provider.SqlServer => o => o.UseSqlServer(SqlServerConnectionString(name),
                m => { if (retryOnFailure) m.EnableRetryOnFailure(); if (SqlTimeout is { } t) m.CommandTimeout(t); }),
            _ => Sqlite(name),
        };
    }

    /// <summary>VETOABLE_TEST_SQL_TIMEOUT (seconds): a longer command timeout for a slow or shared machine (SQL Server under emulation). Unset: the driver default.</summary>
    private static int? SqlTimeout => int.TryParse(Environment.GetEnvironmentVariable("VETOABLE_TEST_SQL_TIMEOUT"), out var t) && t > 0 ? t : null;

    private string SqlServerConnectionString(string database)
    {
        var b = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_ms.GetConnectionString()) { InitialCatalog = database, TrustServerCertificate = true };
        if (SqlTimeout is { } t) b.CommandTimeout = t;
        return b.ConnectionString;
    }

    /// <summary>A temporary file: several connections, real locking, like an app (shared in-memory cache locks tables instead).</summary>
    private static Action<DbContextOptionsBuilder> Sqlite(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{name}.db");
        return o => o.UseSqlite($"Data Source={path};Pooling=False");
    }

    /// <summary>A second raw connection to the same database (what an action with Dapper would open).</summary>
    public static Func<System.Data.Common.DbConnection> OtherConnection(Action<DbContextOptionsBuilder> use)
    {
        var b = new DbContextOptionsBuilder();
        use(b);
        var cs = b.Options.Extensions.OfType<Microsoft.EntityFrameworkCore.Infrastructure.RelationalOptionsExtension>().Single().ConnectionString!;
        return b.Options.Extensions.OfType<Microsoft.EntityFrameworkCore.Infrastructure.RelationalOptionsExtension>().Single() switch
        {
            Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal.NpgsqlOptionsExtension => () => new Npgsql.NpgsqlConnection(cs),
            Microsoft.EntityFrameworkCore.SqlServer.Infrastructure.Internal.SqlServerOptionsExtension => () => new Microsoft.Data.SqlClient.SqlConnection(cs),
            _ => () => new Microsoft.Data.Sqlite.SqliteConnection(cs + ";Default Timeout=1"),
        };
    }

    public static readonly Provider[] Providers = [Provider.Sqlite, Provider.Postgres, Provider.SqlServer];
    public static TheoryData<Provider> All => new(Providers);
}

[CollectionDefinition("db")]
public sealed class DbCollection : ICollectionFixture<Databases>;
