using Microsoft.EntityFrameworkCore;
using Vetoable.AspNetCore.Tests.Visibility;

namespace Vetoable.Matrix.Tests;

// The visibility grid (tests/Vetoable.AspNetCore.Tests/VisibilityGrid) on every provider: rows a change creates are judged in memory,
// join rows by their ends, and each provider makes keys and compares text in its own way. The SQLite class needs no container.

public sealed class VisibilityGridOnSqlite(GridHost host) : VisibilityGrid(host), IClassFixture<GridHost>
{
    protected override Action<DbContextOptionsBuilder>? Database => null;
}

[Collection("db")]
public sealed class VisibilityGridOnPostgres(Databases dbs, GridHost host) : VisibilityGrid(host), IClassFixture<GridHost>
{
    protected override Action<DbContextOptionsBuilder>? Database => dbs.Fresh(Provider.Postgres);
}

[Collection("db")]
public sealed class VisibilityGridOnSqlServer(Databases dbs, GridHost host) : VisibilityGrid(host), IClassFixture<GridHost>
{
    protected override Action<DbContextOptionsBuilder>? Database => dbs.Fresh(Provider.SqlServer);
}
