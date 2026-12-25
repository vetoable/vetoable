using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// SQLite has no schemas, so Entity Framework warns that the schema of each of Vetoable's tables is ignored. The README says
/// "once for each of Vetoable's own tables": the context that creates the tables in a fresh database must not say it again.
/// </summary>
public class SchemaWarningTests
{
    private sealed class Lines : ILoggerProvider, ILogger
    {
        public readonly List<string> All = new();
        public ILogger CreateLogger(string category) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f) { lock (All) All.Add($"{level}: {f(state, ex)}"); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a package's tables are created by a context of their own too
    public async Task On_SQLite_the_ignored_schema_is_said_once_for_each_table(bool withPackage)
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var log = new Lines();
        var s = new ServiceCollection();
        // Entity Framework says the warning when it builds a model and keeps the model for the whole process, so after any
        // other test with CatalogDb there would be nothing to count. A memory cache of this test's own gives it a model of
        // its own, built once here.
        using var models = new MemoryCache(new MemoryCacheOptions());
        s.AddDbContext<CatalogDb>(o => o.UseSqlite(connection).UseMemoryCache(models));
        s.AddScoped<CatalogActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddLogging(b => b.AddProvider(log));
        if (withPackage) s.AddVetoablePackage(new FakePackage());
        s.AddVetoable<CatalogDb>(v => v.AddActions<CatalogActions>());
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDb>();
            db.Database.EnsureCreated();
            db.Items.Add(new CatalogItem { Id = 99, Name = "Adventurer GPS Watch", Price = 109.99m, AvailableStock = 100, RestockThreshold = 10 });
            db.SaveChanges();
        }
        // The first use creates Vetoable's tables (a fresh database), through a context of their own.
        var call = sp.GetRequiredService<ActionRegistry>().Call("stock.add", new { id = 99, quantity = 1 });
        await sp.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("sam"), InitiatorKind.Human);

        List<string> said;
        lock (log.All) said = log.All.Where(l => l.Contains("SQLite does not support schemas", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(said); // the warning is there to count
        Assert.Contains(said, l => l.Contains(nameof(ChangeSetRow), StringComparison.Ordinal));
        Assert.Equal(withPackage, said.Any(l => l.Contains(nameof(FakeNote), StringComparison.Ordinal)));
        var repeated = said.GroupBy(l => l).Where(g => g.Count() > 1).Select(g => $"{g.Count()}x {g.Key}").ToList();
        Assert.True(repeated.Count == 0, string.Join("\n", repeated));
    }
}
