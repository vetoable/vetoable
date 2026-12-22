// The SQLite cases of tests/Vetoable.Matrix.Tests/S5TailTests.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

public sealed class CleanDb2(DbContextOptions<CleanDb2> o) : DbContext(o)
{
    public DbSet<Ticket> Tickets => Set<Ticket>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Ticket>().Property(t => t.Id).ValueGeneratedNever();
}

public sealed class Clashing { public int Id { get; set; } }
public sealed class ClashDb(DbContextOptions<ClashDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Clashing>().ToTable("Audit");
}

public sealed class LogList : ILoggerProvider
{
    public readonly List<string> Lines = new();
    public ILogger CreateLogger(string category) => new L(this, category);
    public void Dispose() { }
    private sealed class L(LogList owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f)
        { lock (owner.Lines) owner.Lines.Add($"{level} {category}: {f(state, ex)}"); }
    }
}

/// <summary>Sprint 5: the sprint 4 tails for 10 (T4, S4-9, S4-14, S4-15).</summary>
[Collection("sqlite-db")]
public class S5TailTests(Databases dbs)
{
    private static ServiceCollection Services(Action<DbContextOptionsBuilder> use, LogList? log = null)
    {
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        if (log is not null) s.AddLogging(b => b.AddProvider(log).SetMinimumLevel(LogLevel.Debug));
        return s;
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task S4_14_the_first_start_logs_no_failing_command(Provider p)
    {
        var log = new LogList();
        var use = dbs.Fresh(p);
        var s = Services(use, log);
        s.AddDbContext<CleanDb>(o => use(o));
        s.AddVetoable<CleanDb>();
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) { var db = scope.ServiceProvider.GetRequiredService<CleanDb>(); db.Database.EnsureCreated(); db.Tickets.Add(new Ticket { Id = 1 }); db.SaveChanges(); }
        await sp.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default); // creates Vetoable's tables
        Assert.DoesNotContain(log.Lines, l => l.StartsWith("Error") && l.Contains("Failed executing DbCommand"));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task T4_two_instances_creating_the_tables_at_once_both_end_up_working(Provider p)
    {
        var use = dbs.Fresh(p);
        var s = Services(use);
        s.AddDbContext<CleanDb>(o => use(o));
        s.AddDbContext<CleanDb2>(o => use(o));
        s.AddVetoable<CleanDb>();
        await using var sp1 = s.BuildServiceProvider();
        var s2 = Services(use);
        s2.AddDbContext<CleanDb2>(o => use(o));
        s2.AddVetoable<CleanDb2>(); // another context type: its own once-per-database cache, as another instance would have
        await using var sp2 = s2.BuildServiceProvider();
        using (var scope = sp1.CreateScope()) scope.ServiceProvider.GetRequiredService<CleanDb>().Database.EnsureCreated();
        await Task.WhenAll(
            Task.Run(() => sp1.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default)),
            Task.Run(() => sp2.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default)));
        Assert.Empty(await sp2.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default));
    }

    [Fact]
    public async Task S4_9_startup_says_which_vetoable_json_it_read()
    {
        var use = dbs.Fresh(Provider.Sqlite);
        var s = Services(use);
        s.AddDbContext<CleanDb>(o => use(o));
        s.AddVetoable<CleanDb>(v => v.UseJson("""{ "entities": {} }"""));
        await using var sp = s.BuildServiceProvider();
        Assert.Contains(sp.GetRequiredService<VetoableHealth>().Notes, n => n.Contains("vetoable.json given in code"));

        var s2 = Services(use);
        s2.AddDbContext<CleanDb>(o => use(o));
        s2.AddVetoable<CleanDb>();
        await using var sp2 = s2.BuildServiceProvider();
        Assert.Contains(sp2.GetRequiredService<VetoableHealth>().Notes, n => n.Contains("No vetoable.json") || n.Contains("loaded from"));
    }

    [Fact]
    public void S4_15_on_sqlite_an_app_table_named_like_vetoables_stops_startup()
    {
        var use = dbs.Fresh(Provider.Sqlite);
        var s = Services(use);
        s.AddDbContext<ClashDb>(o => use(o));
        s.AddVetoable<ClashDb>();
        using var sp = s.BuildServiceProvider();
        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<SemanticModel>());
        Assert.Contains("Audit", ex.Message);
    }
}
