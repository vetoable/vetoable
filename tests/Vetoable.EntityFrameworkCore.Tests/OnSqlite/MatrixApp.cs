// The SQLite cases of tests/Vetoable.Matrix.Tests/MatrixApp.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>
/// A small app of its own on a fresh database of one provider: the one line, the default authorizer (priya and marcus approve),
/// a suggestion applied with its last approval. For tests that need their own model, not the shop's.
/// </summary>
public sealed class MatrixApp<TDb> : IAsyncDisposable where TDb : DbContext
{
    public static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus");

    public ServiceProvider Services { get; }
    public ChangeSetService Vetoable => Services.GetRequiredService<ChangeSetService>();
    public ActionRegistry Actions => Services.GetRequiredService<ActionRegistry>();

    public MatrixApp(Action<DbContextOptionsBuilder> useDatabase, Action<VetoableBuilder> vetoable, Action<IServiceCollection>? services = null, Action<TDb>? seed = null,
        bool create = true)
    {
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya,marcus")]).Build());
        s.AddDbContext<TDb>(o => useDatabase(o));
        s.AddVetoable<TDb>(v => { vetoable(v); v.Options = v.Options with { AutoApplyOnFinalApproval = true }; });
        services?.Invoke(s); // after the line: what builds on it (an MCP server's tools) is registered here
        Services = s.BuildServiceProvider();
        if (!create) return; // a second start of the same app on the same database
        Query(db => { db.Database.EnsureCreated(); seed?.Invoke(db); return db.SaveChanges(); });
    }

    public T Query<T>(Func<TDb, T> read)
    {
        using var scope = Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<TDb>());
    }

    public Task<ChangeSet> Propose(string action, object args, Principal? by = null, InitiatorKind initiator = InitiatorKind.Human) =>
        Vetoable.ProposeAsync(Actions.Call(action, args), by ?? Jordan, initiator);

    /// <summary>Whether this app drops its database when it is disposed: false for an app that shares it with one that is still in use.</summary>
    public bool DropOnDispose { get; init; } = true;

    public async ValueTask DisposeAsync()
    {
        if (DropOnDispose)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TDb>().Database;
            db.SetCommandTimeout(120); // a loaded machine is slow to drop
            // SQL Server will not drop a database another session still uses: end those sessions first.
            if (db.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer" && await db.CanConnectAsync())
                await db.ExecuteSqlRawAsync("ALTER DATABASE CURRENT SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
            await db.EnsureDeletedAsync();
        }
        await Services.DisposeAsync();
    }
}
