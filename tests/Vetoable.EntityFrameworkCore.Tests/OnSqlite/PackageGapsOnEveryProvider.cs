// The SQLite cases of tests/Vetoable.Matrix.Tests/PackageGapsOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>
/// ADR 0026 points 18 and 26: the tables of the core and of a package are made at host start, so a package may read its own first; and the script of a
/// fresh package checks that its stamp is absent. The fake package is test code and ships in no package.
/// </summary>
[Collection("sqlite-db")]
public class PackageGapsOnEveryProvider(Databases dbs)
{
    private static Shop Start(Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> use, FakePackage package, bool seed = false, Action<VetoableBuilder>? configure = null) =>
        new(useDatabase: use, seed: seed, extra: s => s.AddVetoablePackage(package), configureVetoable: v => { v.AddPackageActions<FakeActions>("fake"); configure?.Invoke(v); });

    private static Task Touch(Shop app) => app.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default);

    private static int? PackageStamp(Shop app) => app.Query(db => db.Set<PackageRow>().AsNoTracking().Where(r => r.Id == "fake").Select(r => (int?)r.Version).SingleOrDefault());

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_package_reads_its_own_table_first_because_host_start_makes_the_tables_and_an_app_without_a_package_is_unchanged(Provider p)
    {
        await using var app = new BareApp(dbs.Fresh(p), new FakePackage(1)); // the app's schema only: none of Vetoable's tables, none of the package's
        Assert.Null(app.PackageStamp);
        await app.StartAsync(); // host start: no call of the core's store before it (ADR 0026 point 18)
        Assert.Equal(1, app.PackageStamp);
        Assert.Equal(VetoableSchemaRow.Current, app.CoreStamp);
        Assert.Empty(app.Query(db => db.Set<FakeNote>().ToList())); // the package's first read works
        await app.StartAsync(); // a second start has nothing to do, and the tables are not made twice
        Assert.Equal(1, app.PackageStamp);
        Assert.Single(app.Services.GetRequiredService<VetoableHealth>().Notes, n => n.Contains("created the tables of package 'fake'"));

        await using var plain = new BareApp(dbs.Fresh(p)); // no package: nothing is made at start, as before
        await plain.StartAsync();
        Assert.Null(plain.CoreStamp);
        Assert.False(plain.Query(db => UpgradeRig.HasColumn(db, "ChangeSets", "Id")));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task At_host_start_with_UpgradeTables_off_a_fresh_package_stops_the_start_and_makes_no_table_of_its_own(Provider p)
    {
        await using var app = new BareApp(dbs.Fresh(p), new FakePackage(1), o => o with { UpgradeTables = false });
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
        Assert.Contains("are not in this database yet, and UpgradeTables is off", ex.Message);
        Assert.False(app.Query(db => UpgradeRig.HasColumn(db, "fake_Notes", "Text")));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_step_adds_a_guid_column_with_the_providers_own_type_and_ef_reads_back_what_it_wrote(Provider p)
    {
        var use = dbs.Fresh(p);
        await using (var first = new BareApp(use, new GuidPackage(1))) await first.StartAsync();
        await using var app = new BareApp(use, new GuidPackage(2));
        await app.StartAsync(); // the step 1 to 2 runs: a Guid column
        var id = Guid.NewGuid();
        app.Query(db => { db.Set<GuidThing>().Add(new GuidThing { Id = 1, Ref = id }); db.Set<GuidThing>().Add(new GuidThing { Id = 2 }); return db.SaveChanges(); });
        Assert.Equal([id, null], app.Query(db => db.Set<GuidThing>().OrderBy(t => t.Id).Select(t => t.Ref).ToList()));
        Assert.True(app.Query(db => UpgradeRig.HasColumn(db, "gp_Things", "Ref")));
        Assert.Equal(id, app.Query(db => db.Set<GuidThing>().Single(t => t.Ref == id).Ref)); // a filter on it reads the same text
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Instruction_refs_that_differ_only_by_case_insert_once_and_the_filter_ignores_case_on_every_provider(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        var agent = Principal.Human("sam").Via(Principal.Agent("agent:mcp"));
        var refs = new[] { new InstructionRef("Lessons", "L1", 1), new InstructionRef("lessons", "l1", 1), new InstructionRef("emoji", "\U0001F600", 1) };
        // SQL Server's case-insensitive collation would collide on the key of the second and fail the suggestion's insert.
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "case" }), agent, InitiatorKind.Agent, options: new ProposeOptions { Instructions = refs });
        Assert.Equal([("lessons", "l1", 1)], shop.Query(db => db.Set<ChangeSetInstructionRow>().AsEnumerable().Select(r => (r.Source, r.InstructionId, r.Version)).ToList()));
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        foreach (var (source, id) in new[] { ("lessons", "l1"), ("LESSONS", "L1"), ("Lessons", "l1") })
            Assert.Equal([cs.Id], (await store.ListPageAsync(new ChangeSetPageQuery(Enum.GetValues<ChangeSetStatus>(), 10) with { InstructionSource = source, InstructionId = id }, default)).Select(c => c.Id));
        Assert.Empty(await ((IStoredCopies)store).CheckCopiesAsync([cs.Id], default)); // outside the BMP and not indexable: no false finding
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_script_of_a_fresh_package_checks_that_its_stamp_is_absent_so_a_second_run_stops_with_a_plain_message(Provider p)
    {
        var use = dbs.Fresh(p);
        await using var core = new Shop(useDatabase: use, seed: true);
        await Touch(core); // the core's tables are there; no package yet
        await using var app = Start(use, new FakePackage(1), configure: v => v.Options = v.Options with { UpgradeTables = false });
        using var scope = app.Services.CreateScope();
        var script = await VetoableUpgrade.ScriptAsync(scope.ServiceProvider.GetRequiredService<ShopDb>());
        Assert.Contains(p == Provider.Sqlite ? "-- Check first: SELECT 1 FROM" : "IF EXISTS", script);
        app.Query(db => { ScriptRig.Run(db, script); return 0; }); // the DBA runs it once
        Assert.Equal(1, PackageStamp(app));
        var again = Assert.ThrowsAny<Exception>(() => app.Query(db => { ScriptRig.Run(db, script); return 0; })); // and by mistake again
        if (p != Provider.Sqlite) Assert.Contains("already has its tables", again.ToString()); // SQLite has no way to say it: the CREATE TABLE fails, nothing changes
        Assert.Equal(1, PackageStamp(app));
        Assert.Empty(app.Query(db => db.Set<FakeNote>().ToList()));
    }
}
