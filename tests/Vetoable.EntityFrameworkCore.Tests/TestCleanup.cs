using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// Dropping a test database is slow on a loaded machine (CI flake: "ALTER DATABASE CURRENT SET SINGLE_USER WITH ROLLBACK
/// IMMEDIATE" timed out at the default 30 s in a SQL Server fixture's cleanup). Cleanup commands get a long timeout:
/// VETOABLE_TEST_SQL_TIMEOUT seconds when set, else 120 s.
/// </summary>
public static class TestCleanup
{
    public const string Variable = "VETOABLE_TEST_SQL_TIMEOUT";

    public static TimeSpan Timeout => Parse(Environment.GetEnvironmentVariable(Variable));

    internal static TimeSpan Parse(string? seconds) =>
        int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var s) && s > 0 ? TimeSpan.FromSeconds(s) : TimeSpan.FromSeconds(120);

    /// <summary>The database with the cleanup timeout on its commands: call it before the ALTER and EnsureDeleted.</summary>
    public static DatabaseFacade ForCleanup(this DatabaseFacade db)
    {
        if (db.IsRelational()) db.SetCommandTimeout(Timeout);
        return db;
    }
}
