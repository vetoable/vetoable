using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vetoable.EntityFrameworkCore.Tests.Frozen;
using Vetoable.EntityFrameworkCore.Tests.OnSqlite;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0025: the list of steps, the words of the refusals, the script, and what `upgrade --script` writes.</summary>
[Collection("process-environment")]
public class SchemaUpgradeTests
{
    private sealed class Lifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _started = new(), _stopping = new(), _stopped = new();
        public CancellationToken ApplicationStarted => _started.Token;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => _stopped.Token;
        public void StopApplication() => _stopping.Cancel();
        public void Started() => _started.Cancel();
        public bool Stopping => _stopping.IsCancellationRequested;
    }

    [Fact]
    public void The_steps_are_in_order_without_a_gap_and_end_at_the_current_version()
    {
        var steps = UpgradeSteps.All;
        for (var i = 0; i < steps.Count; i++) Assert.Equal(UpgradeSteps.Oldest + i, steps[i].From);
        Assert.Equal(VetoableSchemaRow.Current, steps[^1].To);
        Assert.Equal(4, UpgradeSteps.Oldest); // the first schema a release can read: earlier ones never shipped
    }

    [Fact]
    public void Every_step_has_a_frozen_snapshot_of_the_version_it_leaves_and_every_snapshot_a_step()
    {
        Assert.Equal(UpgradeSteps.All.Select(s => s.From).Order(), FrozenSchemas.Versions.Order());
        foreach (var v in FrozenSchemas.Versions) Assert.NotNull(UpgradeSteps.From(v));
    }

    [Fact]
    public void The_refusals_name_an_export_or_a_script_and_never_say_to_drop_anything_or_use_a_developers_word()
    {
        foreach (var text in new[] { VetoableUpgrade.NewerText, VetoableUpgrade.PreReleaseText, VetoableUpgrade.SwitchedOffText })
        {
            Assert.DoesNotMatch(@"(?i)\b(drop|delete|truncate|wipe|git|commit|branch|merge|rebase|pull request)\b", text);
            Assert.Contains("{0}", text);
            Assert.Contains("{1}", text);
        }
        Assert.Contains("export it first", VetoableUpgrade.PreReleaseText);
        Assert.Contains("vetoable upgrade --script", VetoableUpgrade.SwitchedOffText);
        Assert.True(new VetoableOptions().UpgradeTables); // on by default
    }

    [Fact]
    public async Task The_script_of_a_current_database_says_there_is_nothing_to_run_and_of_an_empty_one_that_the_tables_come_with_the_first_start()
    {
        await using var shop = new Shop();
        using var scope = shop.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        Assert.Contains("Nothing to run", await VetoableUpgrade.ScriptAsync(db));
        await db.Database.ExecuteSqlRawAsync("DROP TABLE \"Schema\"");
        await Assert.ThrowsAsync<InvalidOperationException>(() => VetoableUpgrade.ScriptAsync(db)); // no stamp: the script cannot name a version, and says why
    }

    [Fact]
    public async Task The_script_service_writes_the_pending_sql_changes_nothing_and_stops_the_app_and_the_startup_check_leaves_the_database_alone()
    {
        var use = new Databases().Fresh(OnSqlite.Provider.Sqlite);
        await using var rig = await UpgradeRig.BuildAsync(4, use);
        var file = Path.Combine(Path.GetTempPath(), $"vetoable-{Guid.NewGuid():N}.sql");
        Environment.SetEnvironmentVariable(VetoableUpgrade.ScriptVariable, file);
        try
        {
            var lifetime = new Lifetime();
            await using var app = rig.Start(v => v.Options = v.Options with { UpgradeTables = false }, // the check would refuse; the script is what is asked for
                s => s.AddSingleton<IHostApplicationLifetime>(lifetime));
            await app.Services.GetServices<IHostedService>().OfType<VetoableUpgradeScriptService<ShopDb>>().Single().StartAsync(default);
            await UpgradeRig.StartAsync(app); // the schema check stands aside: no refusal, no upgrade
            var script = await File.ReadAllTextAsync(file);
            Assert.Contains("from schema version 4 to " + VetoableSchemaRow.Current, script);
            Assert.Contains("ALTER TABLE", script);
            Assert.Equal(4, UpgradeRig.Stamp(app));
            Assert.False(app.Query(db => UpgradeRig.HasColumn(db, "Audit", "HashVersion")));
            Assert.False(lifetime.Stopping);
            lifetime.Started();
            Assert.True(lifetime.Stopping); // it stops itself once started, like init
        }
        finally { Environment.SetEnvironmentVariable(VetoableUpgrade.ScriptVariable, null); if (File.Exists(file)) File.Delete(file); }
    }

    private static List<string> Snapshot(Shop app) => app.Query(db =>
    {
        var text = new List<string>();
        foreach (var sql in new[]
                 {
                     "SELECT \"Id\" || '|' || \"Version\" || '|' || \"Status\" || '|' || \"Json\" AS \"Value\" FROM \"ChangeSets\" ORDER BY \"Id\"",
                     "SELECT \"Id\" || '|' || \"State\" || '|' || \"Attempts\" || '|' || COALESCE(\"ClaimedUntilUtc\", '') AS \"Value\" FROM \"Outbox\" ORDER BY \"Id\"",
                     "SELECT \"Seq\" || '|' || \"Hash\" AS \"Value\" FROM \"Audit\" ORDER BY \"Seq\"",
                     "SELECT \"Version\" AS \"Value\" FROM \"Schema\"",
                 })
            text.AddRange(db.Database.SqlQueryRaw<string>(sql).ToList());
        return text;
    });

    [Fact]
    public async Task In_script_mode_with_UpgradeTables_on_nothing_is_upgraded_expired_applied_or_delivered()
    {
        var use = new Databases().Fresh(OnSqlite.Provider.Sqlite);
        await using var rig = await UpgradeRig.BuildAsync(4, use);
        var file = Path.Combine(Path.GetTempPath(), $"vetoable-{Guid.NewGuid():N}.sql");
        Environment.SetEnvironmentVariable(VetoableUpgrade.ScriptVariable, file);
        try
        {
            await using var app = rig.Start(extra: s => { s.AddSingleton<IHostApplicationLifetime>(new Lifetime()); s.AddVetoableBackground<ShopDb>(o => o.Interval = TimeSpan.FromMilliseconds(20)); });
            // Due: every pending suggestion is past its time, so a sweeper that ran would expire them.
            app.Query(db => db.Database.ExecuteSqlRaw("UPDATE \"ChangeSets\" SET \"ExpiresAtTicks\" = 1 WHERE \"Status\" = 'Pending'"));
            var before = Snapshot(app);
            Assert.Equal("4", before[^1]);
            Assert.Contains(before, l => l.Contains("|Pending|", StringComparison.Ordinal)); // there is something to expire
            Assert.Contains(before, l => l.EndsWith("|Pending|0|", StringComparison.Ordinal)); // and an outbox row to deliver

            foreach (var service in app.Services.GetServices<IHostedService>()) // the whole host, as `run` starts it
                await service.StartAsync(default);
            await Task.Delay(400); // the sweeper and the dispatcher would have run several rounds by now

            Assert.Equal(before, Snapshot(app)); // stamp, rows, outbox, audit: not one byte moved
            Assert.Contains("ALTER TABLE", await File.ReadAllTextAsync(file));
            // Any other first use of the tables is refused the same way, so nothing else can upgrade or create them.
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 10, default));
            Assert.Contains("changes nothing in this database", ex.Message);
            await Assert.ThrowsAsync<InvalidOperationException>(() => app.Services.GetRequiredService<VetoableSweeper>().SweepOnceAsync(default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => app.Services.GetRequiredService<VetoableDispatcher<ShopDb>>().DispatchOnceAsync(default));
            Assert.Equal(before, Snapshot(app));
        }
        finally { Environment.SetEnvironmentVariable(VetoableUpgrade.ScriptVariable, null); if (File.Exists(file)) File.Delete(file); }
    }
}
