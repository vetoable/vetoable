// The SQLite cases of tests/Vetoable.Matrix.Tests/SchemaVersionOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>Review B-3: the one line creates its tables with a schema stamp; at startup an older stamp is a plain message.</summary>
[Collection("sqlite-db")]
public class SchemaVersionOnEveryProvider(Databases dbs)
{
    private static ServiceProvider App(Action<DbContextOptionsBuilder> use)
    {
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        s.AddLogging();
        s.AddDbContext<CleanDb>(o => use(o));
        s.AddVetoable<CleanDb>();
        return s.BuildServiceProvider();
    }

    private static IHostedService Check(IServiceProvider sp) => sp.GetServices<IHostedService>().Single(h => h.GetType().Name.StartsWith("VetoableSchemaCheck"));

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Created_with_the_stamp_and_an_older_one_stops_the_next_start(Provider p)
    {
        var use = dbs.Fresh(p);
        await using (var first = App(use))
        {
            using (var scope = first.CreateScope()) scope.ServiceProvider.GetRequiredService<CleanDb>().Database.EnsureCreated();
            await Check(first).StartAsync(default); // no Vetoable tables yet: nothing to check, the first use creates them
            Assert.Empty(await first.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 10, default));
            using var scope2 = first.CreateScope();
            var db = scope2.ServiceProvider.GetRequiredService<CleanDb>();
            Assert.Equal(VetoableSchemaRow.Current, db.Set<VetoableSchemaRow>().Single().Version);
            await Check(first).StartAsync(default); // current: starts
            db.Set<VetoableSchemaRow>().ExecuteUpdate(s => s.SetProperty(r => r.Version, 0)); // as a pre-release build left it
        }
        await using var restarted = App(use);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Check(restarted).StartAsync(default));
        Assert.Contains("pre-release build", ex.Message);
        Assert.DoesNotContain("drop", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
