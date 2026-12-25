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

    private static async Task<string> ScriptOf(Shop app)
    {
        using var scope = app.Services.CreateScope();
        return await VetoableUpgrade.ScriptAsync(scope.ServiceProvider.GetRequiredService<ShopDb>());
    }

    [Fact]
    public async Task The_script_is_one_transaction_and_for_each_step_the_check_the_stamp_and_the_steps_statements()
    {
        await using var rig = await UpgradeRig.BuildAsync(6, new Databases().Fresh(OnSqlite.Provider.Sqlite));
        await using var app = rig.Start(v => v.Options = v.Options with { UpgradeTables = false });
        var script = await ScriptOf(app);
        Assert.Equal(
            """
            -- Vetoable: upgrade the tables from schema version 6 to 8.
            -- Run once, as one script, while no older instance of the app runs. It only adds columns and indexes and fills them;
            -- it does not change the audit log. If the check at the top fails, nothing has been changed.
            -- With the sqlite3 shell, put `.bail on` first.
            BEGIN IMMEDIATE;
            -- Check first: SELECT "Version" FROM "Schema" WHERE "Id" = 1; must say 6.
            UPDATE "Schema" SET "Version" = 7 WHERE "Id" = 1 AND "Version" = 6;
            ALTER TABLE "Audit" ADD COLUMN "HashVersion" INTEGER NOT NULL DEFAULT 1;
            CREATE TABLE "AuditHeads" ("ChainId" TEXT NOT NULL, "Entries" INTEGER NOT NULL, "LastSeq" INTEGER NOT NULL, CONSTRAINT "PK_AuditHeads" PRIMARY KEY ("ChainId"));
            INSERT INTO "AuditHeads" ("ChainId", "Entries", "LastSeq") SELECT "ChangeSetId", COUNT(*), MAX("Seq") FROM "Audit" GROUP BY "ChangeSetId";
            CREATE INDEX "IX_AuditHeads_LastSeq" ON "AuditHeads" ("LastSeq");
            -- Check first: SELECT "Version" FROM "Schema" WHERE "Id" = 1; must say 7.
            UPDATE "Schema" SET "Version" = 8 WHERE "Id" = 1 AND "Version" = 7;
            CREATE TABLE "ChangeSetInstructions" ("ChangeSetId" TEXT NOT NULL, "Source" TEXT NOT NULL, "InstructionId" TEXT NOT NULL, "Version" INTEGER NOT NULL, CONSTRAINT "PK_ChangeSetInstructions" PRIMARY KEY ("ChangeSetId", "Source", "InstructionId", "Version"));
            INSERT INTO "ChangeSetInstructions" ("ChangeSetId", "Source", "InstructionId", "Version") SELECT DISTINCT c."Id", lower(json_extract(e.value, '$.Source')), lower(json_extract(e.value, '$.Id')), json_extract(e.value, '$.Version') FROM "ChangeSets" c, json_each(c."Json", '$.Origin.Instructions') e WHERE length(json_extract(e.value, '$.Source')) BETWEEN 1 AND 64 AND length(json_extract(e.value, '$.Id')) BETWEEN 1 AND 256 AND json_extract(e.value, '$.Source') NOT GLOB '*[^A-Za-z0-9._:-]*' AND json_extract(e.value, '$.Id') NOT GLOB '*[^A-Za-z0-9._:-]*';
            CREATE INDEX "IX_ChangeSetInstructions_Source_InstructionId" ON "ChangeSetInstructions" ("Source", "InstructionId");
            COMMIT;

            """.ReplaceLineEndings("\n"), script);
        Assert.Equal(6, UpgradeRig.Stamp(app)); // printing changed nothing
        app.Query(db => { ScriptRig.Run(db, script); return 0; }); // the DBA runs it once
        Assert.Equal(VetoableSchemaRow.Current, UpgradeRig.Stamp(app));
        Assert.True(app.Query(db => UpgradeRig.HasColumn(db, "Audit", "HashVersion")));
        Assert.Equal($"-- Vetoable's tables are at schema version {VetoableSchemaRow.Current}. Nothing to run.\n", await ScriptOf(app));
    }

    [Fact]
    public async Task The_script_names_the_packages_whose_tables_it_makes_or_upgrades_and_does_each_under_its_own_check()
    {
        var use = new Databases().Fresh(OnSqlite.Provider.Sqlite);
        // Version 1 of one package is in the database; the app now has its version 2 and a package the database has never seen.
        await using var first = new Shop(useDatabase: use, extra: s => s.AddVetoablePackage(new FakePackage(1)));
        await first.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default);
        await using var app = new Shop(useDatabase: use, seed: false, extra: s => { s.AddVetoablePackage(new FakePackage(2)); s.AddVetoablePackage(new GuidPackage(1)); },
            configureVetoable: v => v.Options = v.Options with { UpgradeTables = false });
        var script = await ScriptOf(app);
        // The CREATE TABLE of a new package is written by EF Core, with the line ends of the machine it runs on.
        Assert.Equal(
            """
            -- Vetoable: upgrade the tables from schema version 8 to 8 and the tables of fake, gp.
            -- Run once, as one script, while no older instance of the app runs. It only adds columns and indexes and fills them;
            -- it does not change the audit log. If the check at the top fails, nothing has been changed.
            -- With the sqlite3 shell, put `.bail on` first.
            BEGIN IMMEDIATE;
            -- Package gp: create its tables (schema version 1).
            -- Check first: SELECT 1 FROM "Packages" WHERE "Id" = 'gp'; must return no row.
            CREATE TABLE "gp_Things" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_gp_Things" PRIMARY KEY
            );
            INSERT INTO "Packages" ("Id", "Version") VALUES ('gp', 1);
            -- Package fake: schema version 1 to 2.
            -- Check first: SELECT "Version" FROM "Packages" WHERE "Id" = 'fake'; must say 1.
            UPDATE "Packages" SET "Version" = 2 WHERE "Id" = 'fake' AND "Version" = 1;
            ALTER TABLE "fake_Notes" ADD COLUMN "Tag" TEXT NULL;
            COMMIT;

            """.ReplaceLineEndings("\n"), script.ReplaceLineEndings("\n"));
        app.Query(db => { ScriptRig.Run(db, script); return 0; });
        Assert.Equal([("fake", 2), ("gp", 1)], app.Query(db => db.Set<PackageRow>().AsNoTracking().OrderBy(r => r.Id).ToList()).Select(r => (r.Id, r.Version)));
        Assert.True(app.Query(db => UpgradeRig.HasColumn(db, "fake_Notes", "Tag")));
        Assert.Equal($"-- Vetoable's tables are at schema version {VetoableSchemaRow.Current}. Nothing to run.\n", await ScriptOf(app));
    }
}
