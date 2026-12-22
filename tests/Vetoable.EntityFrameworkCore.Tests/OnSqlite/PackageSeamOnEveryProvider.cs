// The SQLite cases of tests/Vetoable.Matrix.Tests/PackageSeamOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>
/// ADR 0026: what a package can do with the extension points - its own tables and stamp, its own audit entries, the trial mark - and
/// what it cannot: touch the core's stamp or tables, write a core event, set the trial mark later, apply a trial suggestion.
/// The fake package is test code and ships in no package.
/// </summary>
[Collection("sqlite-db")]
public class PackageSeamOnEveryProvider(Databases dbs)
{
    private static readonly Principal Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus"), Jordan = Principal.Human("jordan");

    private static Shop Start(Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> use, FakePackage package, bool seed = false, Action<VetoableBuilder>? configure = null) =>
        new(useDatabase: use, seed: seed, extra: s => s.AddVetoablePackage(package), configureVetoable: v => { v.AddPackageActions<FakeActions>("fake"); configure?.Invoke(v); });

    private static Task Touch(Shop app) => app.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default);

    private static int? PackageStamp(Shop app) => app.Query(db => db.Set<PackageRow>().AsNoTracking().Where(r => r.Id == "fake").Select(r => (int?)r.Version).SingleOrDefault());

    // ---- the trial mark (ADR 0026 §5.4-5.5) -----------------------------------------------------------------------------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_trial_mark_is_stored_left_out_of_the_review_record_unless_asked_and_cannot_be_changed(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        var viaMcp = Principal.Human("sam").Via(Principal.Agent("agent:mcp"));
        ActionCall Hold(int order) => shop.Actions.Call("orders.hold", new { orderId = order, note = "check" });
        var real = await shop.Vetoable.ProposeAsync(Hold(1048), viaMcp, InitiatorKind.Agent);
        var trial = await shop.Vetoable.ProposeAsync(Hold(1049), viaMcp, InitiatorKind.Agent, options: new ProposeOptions { IsTrial = true, RunId = "run-1" });
        var store = shop.Services.GetRequiredService<IChangeSetStore>();

        Assert.False(real.IsTrial);
        Assert.True((await store.GetAsync(trial.Id, default))!.IsTrial);
        Assert.Equal("run-1", (await store.GetAsync(trial.Id, default))!.Origin.RunId);
        Assert.Equal([true], shop.Query(db => db.Set<ChangeSetRow>().Where(r => r.Id == trial.Id).Select(r => r.IsTrial).ToList())); // the core's own column
        Assert.Contains("\"origin\"", (await store.GetAuditAsync(trial.Id, default)).Single().PayloadJson); // said in the Proposed entry
        Assert.DoesNotContain("origin", (await store.GetAuditAsync(real.Id, default)).Single().PayloadJson); // and only there

        var window = (DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var count = async (bool include) => (await store.CountSuggestionsAsync(new SuggestionCountQuery(window.Item1, window.Item2, IncludeTrial: include), default)).Sum(c => c.Count);
        Assert.Equal(1, await count(false));
        Assert.Equal(2, await count(true));
        var review = async (bool include) => (await ReviewRecord.ReadAsync(store, new ReviewRecordQuery(window.Item1, window.Item2, IncludeTrial: include), default)).Sum(r => r.Suggested);
        Assert.Equal(1, await review(false));
        Assert.Equal(2, await review(true));
        Assert.Equal([trial.Id], (await store.ListPageAsync(new ChangeSetPageQuery([ChangeSetStatus.Pending], 10, ExcludeTrial: false), default)).Where(c => c.IsTrial).Select(c => c.Id)); // lists still show it
        Assert.Equal([real.Id], (await store.ListPageAsync(new ChangeSetPageQuery([ChangeSetStatus.Pending], 10, ExcludeTrial: true), default)).Select(c => c.Id));

        // Never changed: a write that clears the mark or the instructions is refused, and nothing is written.
        var stored = (await store.GetAsync(trial.Id, default))!;
        var audit = new AuditDraft(trial.Id, "Approved", "priya", DateTimeOffset.UtcNow, "{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.TryUpdateAsync(stored with { Version = stored.Version + 1, Origin = ChangeSetOrigin.None }, stored.Version, audit, [], default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.TryUpdateAsync(stored with { Version = stored.Version + 1, Origin = stored.Origin with { Instructions = [new InstructionRef("fake", "l1", 1)] } }, stored.Version, audit, [], default));
        Assert.Equal(1, (await store.GetAsync(trial.Id, default))!.Version);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_trial_suggestion_that_reaches_every_approval_stays_unapplied_and_changes_no_data(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        var before = shop.Query(db => db.Orders.Where(o => o.Id == 1048).Select(o => o.Status + "|" + o.InternalNote).Single());
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "rehearsal" }), Jordan, InitiatorKind.Human, options: new ProposeOptions { IsTrial = true });
        var approved = await shop.Vetoable.ApproveAsync(cs.Id, Priya); // the one approval it needs; the service would apply at once if it were real
        Assert.Equal(ChangeSetStatus.Approved, approved.Status);
        Assert.False(approved.ApplyRequested);
        var ex = await Assert.ThrowsAsync<VetoableException>(() => shop.Vetoable.ApplyAsync(cs.Id, Priya));
        Assert.Equal(TrialRule.NoApplyText, ex.Message);
        await Assert.ThrowsAsync<VetoableException>(() => shop.Vetoable.ApplyAsync(cs.Id)); // as the sweeper
        Assert.Equal(ChangeSetStatus.Approved, (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default))!.Status);
        Assert.Equal(before, shop.Query(db => db.Orders.Where(o => o.Id == 1048).Select(o => o.Status + "|" + o.InternalNote).Single()));

        var rejected = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "rehearsal" }), Jordan, InitiatorKind.Human, options: new ProposeOptions { IsTrial = true });
        Assert.Equal(ChangeSetStatus.Rejected, (await shop.Vetoable.RejectAsync(rejected.Id, Priya, "no")).Status); // a verdict is still recorded
        var real = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "real" }), Jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(real.Id, Priya)).Status); // an ordinary one is not held back
    }

    // ---- a package's own tables (ADR 0026 §5.7) -------------------------------------------------------------------------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_package_creates_its_tables_writes_through_a_normal_suggestion_and_upgrades_one_step_with_its_own_stamp(Provider p)
    {
        var use = dbs.Fresh(p);
        await using var first = Start(use, new FakePackage(1), seed: true); // apps on one database are disposed together at the end: the first one disposed drops it
        {
            first.Auth.Rights.Add("lessons.manage");
            await Touch(first);
            Assert.Equal(1, PackageStamp(first));
            Assert.Equal(VetoableSchemaRow.Current, UpgradeRig.Stamp(first));
            Assert.False(first.Query(db => UpgradeRig.HasColumn(db, "fake_Notes", "Tag")));
            Assert.Contains(first.Services.GetRequiredService<VetoableHealth>().Notes, n => n.Contains("created the tables of package 'fake'"));

            // Its action goes the normal way: suggestion, diff, two people... one approval, apply, audit chain, take back.
            var cs = await first.Vetoable.ProposeAsync(first.Actions.Call("fake.notes.add", new { id = 1, text = "first" }), Jordan, InitiatorKind.Human);
            Assert.Equal("FakeNote", cs.Diff.Changes.Single().Entity);
            Assert.Equal(ChangeSetStatus.Applied, (await first.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
            Assert.Equal("first", first.Query(db => db.Set<FakeNote>().Single().Text));
            var store = first.Services.GetRequiredService<IChangeSetStore>();
            Assert.True(AuditVerifier.Verify((await store.GetAsync(cs.Id, default))!, await store.GetAuditAsync(cs.Id, default)).Intact);
            var back = await first.Vetoable.ProposeRevertAsync(cs.Id, Priya);
            Assert.Equal(ChangeSetStatus.Applied, (await first.Vetoable.ApproveAsync(back.Id, Marcus)).Status);
            Assert.Empty(first.Query(db => db.Set<FakeNote>().ToList()));
        }
        // Not in the semantic model: no agent tool can describe, query or edit it.
        await using var again = Start(use, new FakePackage(1));
            {
            Assert.Null(again.Services.GetRequiredService<SemanticModel>().Entity("FakeNote"));
            Assert.Null(again.Services.GetRequiredService<SemanticModel>().Action("fake.notes.add")); // and its action is no tool
        }

        // A newer package on the same database: step 1 to 2, in its own transaction with its own stamp; the core's stamp is not touched.
        await using var next = Start(use, new FakePackage(2));
        {
            await UpgradeRig.StartAsync(next);
            Assert.Equal(2, PackageStamp(next));
            Assert.Equal(VetoableSchemaRow.Current, UpgradeRig.Stamp(next));
            Assert.True(next.Query(db => UpgradeRig.HasColumn(db, "fake_Notes", "Tag")));
            Assert.Contains("Vetoable upgraded the tables of package 'fake' from schema version 1 to 2.", UpgradeRig.Notes(next));
            await UpgradeRig.StartAsync(next); // and a second start has nothing to do
            Assert.Equal(2, PackageStamp(next));
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_stamp_newer_than_the_package_stops_it_and_with_the_upgrade_off_the_script_lists_the_step_and_changes_nothing(Provider p)
    {
        var use = dbs.Fresh(p);
        await using var first = Start(use, new FakePackage(1), seed: true); // apps on one database are disposed together at the end: the first one disposed drops it
        await Touch(first);

        await using var off = Start(use, new FakePackage(2), configure: v => v.Options = v.Options with { UpgradeTables = false });
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpgradeRig.StartAsync(off));
            Assert.Contains("UpgradeTables is off", ex.Message);
            using var scope = off.Services.CreateScope();
            var script = await VetoableUpgrade.ScriptAsync(scope.ServiceProvider.GetRequiredService<ShopDb>());
            Assert.Contains("Package fake: schema version 1 to 2", script);
            Assert.Contains("fake_Notes", script);
            Assert.Contains("ALTER TABLE", script);
            Assert.Equal(1, PackageStamp(off)); // printing changed nothing
            Assert.False(off.Query(db => UpgradeRig.HasColumn(db, "fake_Notes", "Tag")));
            Assert.Equal(VetoableSchemaRow.Current, UpgradeRig.Stamp(off));
        }

        await using var newer = Start(use, new FakePackage(2));
        {
            newer.Query(db => db.Set<PackageRow>().ExecuteUpdate(s => s.SetProperty(r => r.Version, 3)));
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpgradeRig.StartAsync(newer));
            Assert.Contains("newer than this version of the package knows", ex.Message);
            Assert.Equal(3, PackageStamp(newer)); // nothing written
            Assert.Equal(VetoableSchemaRow.Current, UpgradeRig.Stamp(newer));
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_package_cannot_name_a_core_table_move_the_core_stamp_or_use_a_table_outside_its_own_prefix(Provider p)
    {
        var use = dbs.Fresh(p);
        await using var first = Start(use, new FakePackage(1), seed: true); // apps on one database are disposed together at the end: the first one disposed drops it
        await Touch(first);

        // A step that names a table of the core is refused before it runs.
        await using var greedy = Start(use, new FakePackage(2, s => [$"UPDATE {s.Table(typeof(VetoableSchemaRow))} SET {s.Name("Version")} = 99"]));
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpgradeRig.StartAsync(greedy));
            Assert.Contains("'Schema'", ex.Message);
            Assert.Equal((1, VetoableSchemaRow.Current), (PackageStamp(greedy), UpgradeRig.Stamp(greedy)));
        }
        await using var changes = Start(use, new FakePackage(2, s => [$"DELETE FROM {s.Table(typeof(FakeNote))}"]));
            Assert.Contains("DELETE", (await Assert.ThrowsAsync<InvalidOperationException>(() => UpgradeRig.StartAsync(changes))).Message);

        // A step that moves the core's stamp by a way the text check cannot see: the transaction ends unfinished.
        await using var sneaky = Start(use, new FakePackage(2));
        {
            PackageTables.BeforeEnd.Value = (db, _, _) => db.Set<VetoableSchemaRow>().ExecuteUpdateAsync(s => s.SetProperty(r => r.Version, 99));
            try { Assert.Contains("moved Vetoable's own schema stamp", (await Assert.ThrowsAsync<InvalidOperationException>(() => UpgradeRig.StartAsync(sneaky))).Message); }
            finally { PackageTables.BeforeEnd.Value = null; }
            Assert.Equal((1, VetoableSchemaRow.Current), (PackageStamp(sneaky), UpgradeRig.Stamp(sneaky)));
            Assert.False(sneaky.Query(db => UpgradeRig.HasColumn(db, "fake_Notes", "Tag")));
        }

        // A table outside the package's prefix cannot even be mapped.
        var bad = Assert.Throws<InvalidOperationException>(() => PackageTables.AddModel(new Microsoft.EntityFrameworkCore.ModelBuilder(), new FakePackage(1, table: "notes"), excludeFromMigrations: true));
        Assert.Contains("must be named fake_<Name>", bad.Message);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task With_UpgradeTables_off_a_fresh_package_stops_the_app_and_its_tables_are_in_the_script(Provider p)
    {
        var use = dbs.Fresh(p);
        await using var core = new Shop(useDatabase: use, seed: true); // the core's tables are there; no package yet
        await core.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default);
        await using var app = Start(use, new FakePackage(2), configure: v => v.Options = v.Options with { UpgradeTables = false });
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpgradeRig.StartAsync(app));
        Assert.Contains("are not in this database yet, and UpgradeTables is off", ex.Message);
        Assert.False(app.Query(db => UpgradeRig.HasColumn(db, "fake_Notes", "Text"))); // nothing was created
        using var scope = app.Services.CreateScope();
        var script = await VetoableUpgrade.ScriptAsync(scope.ServiceProvider.GetRequiredService<ShopDb>());
        Assert.Contains("Package fake: create its tables (schema version 2)", script);
        Assert.Contains("CREATE TABLE", script);
        Assert.Contains("fake_Notes", script);
        Assert.Contains("Tag", script); // the model of version 2
        Assert.Contains("INSERT INTO", script);
        Assert.Contains("'fake', 2", script); // and its stamp
        Assert.False(app.Query(db => UpgradeRig.HasColumn(db, "fake_Notes", "Text"))); // printing changed nothing
    }

    // ---- a package's own audit entries (ADR 0026 §5.8) ------------------------------------------------------------------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_package_writes_its_own_entries_into_the_chain_in_its_own_transaction_without_moving_a_version_or_posing_as_a_core_event(Provider p)
    {
        await using var shop = Start(dbs.Fresh(p), new FakePackage(1), seed: true);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "x" }), Jordan, InitiatorKind.Human);
        var log = shop.Services.GetRequiredService<IVetoableAuditLog>();
        var lesson = Guid.NewGuid(); // a subject that is no change set

        using (var scope = shop.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IVetoableDb>().Context;
            await using var tx = await db.Database.BeginTransactionAsync();
            db.Set<FakeNote>().Add(new FakeNote { Id = 7, Text = "lesson" });
            await log.AppendAsync(db, new PackageAuditDraft(lesson, "fake.LessonAdded", "priya", "{\"v\":1}"));
            await log.AppendAsync(db, new PackageAuditDraft(lesson, "fake.LessonSwitchedOff", "priya", "{\"v\":2}"));
            await log.AppendAsync(db, new PackageAuditDraft(cs.Id, "fake.LearningRolledBack", "priya", "{}")); // on a change set's chain too
            await tx.CommitAsync();
        }

        Assert.Equal(7, shop.Query(db => db.Set<FakeNote>().Single().Id)); // the row and the entries were one write
        var chain = await store.GetAuditAsync(lesson, default);
        Assert.Equal(["fake.LessonAdded", "fake.LessonSwitchedOff"], chain.Select(e => e.Event));
        Assert.Equal(chain[0].Hash, chain[1].PrevHash); // one hash chain
        var change = (await store.GetAsync(cs.Id, default))!;
        Assert.Equal(1, change.Version); // moved no version...
        Assert.True(AuditVerifier.Verify(change, await store.GetAuditAsync(cs.Id, default)).Intact); // ...and the chain still verifies
        var positions = (await store.GetAuditAfterAsync(0, 100, default)).Where(e => e.ChangeSetId == cs.Id).ToList();
        Assert.Equal([1L, 1L], positions.Select(e => e.Version)); // the stream's version stays the change set's own
        Assert.True((await AuditVerifier.VerifyAllAsync(store, default)).Intact); // a chain with no change set behind it is not an orphan
        var approved = await shop.Vetoable.ApproveAsync(cs.Id, Priya); // the change set goes on with its own transitions
        Assert.Equal(ChangeSetStatus.Applied, approved.Status);
        Assert.True((await AuditVerifier.VerifyAllAsync(store, default)).Intact);

        // What it cannot write: a core event's name, another package's, a bad name, a huge payload, no subject.
        using var bad = shop.Services.CreateScope();
        var ctx = bad.ServiceProvider.GetRequiredService<IVetoableDb>().Context;
        foreach (var e in new[] { "Approved", "Applied", "other.Thing", "fake.", "fake.Has Space", "fake.a.b" })
            await Assert.ThrowsAsync<VetoableException>(() => log.AppendAsync(ctx, new PackageAuditDraft(lesson, e, "priya", "{}")));
        await Assert.ThrowsAsync<VetoableException>(() => log.AppendAsync(ctx, new PackageAuditDraft(lesson, "fake.Big", "priya", "{\"x\":\"" + new string('a', 4000) + "\"}")));
        await Assert.ThrowsAsync<VetoableException>(() => log.AppendAsync(ctx, new PackageAuditDraft(Guid.Empty, "fake.NoSubject", "priya", "{}")));
        Assert.Equal(2, (await store.GetAuditAsync(lesson, default)).Count);
        // ADR 0029 §9: a package's own chain has no change set to miss it, but it has a head. Its last entry removed, then all of it.
        shop.Query(db => db.Set<AuditRow>().Where(a => a.Seq == chain[1].Seq).ExecuteDelete());
        Assert.Contains((await AuditVerifier.VerifyAllAsync(store, default)).Problems, x => x.Code == AuditProblem.EntriesMissing && x.ChangeSetId == lesson && x.Text.Contains("has 1 entries, but 2 were written"));
        shop.Query(db => db.Set<AuditRow>().Where(a => a.ChangeSetId == lesson).ExecuteDelete());
        Assert.Contains((await AuditVerifier.VerifyAllAsync(store, default)).Problems, x => x.Code == AuditProblem.EntriesMissing && x.ChangeSetId == lesson && x.Text.Contains("has 0 entries"));
    }
}
