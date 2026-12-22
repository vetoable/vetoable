// The SQLite cases of tests/Vetoable.Matrix.Tests/SchemaUpgradeOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Vetoable.EntityFrameworkCore.Tests.Frozen;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>ADR 0025: Vetoable upgrades its own tables - from a database of an old schema, with real rows, on every provider.</summary>
[Collection("sqlite-db")]
public class SchemaUpgradeOnEveryProvider(Databases dbs)
{
    /// <summary>Every provider times every version that has a step. The next bump adds its snapshot to FrozenSchemas and gets its case here.</summary>
    public static TheoryData<Provider, int> Cases()
    {
        var data = new TheoryData<Provider, int>();
        foreach (var p in Databases.Providers) foreach (var v in FrozenSchemas.Versions) data.Add(p, v);
        return data;
    }

    private static string Upgraded(int from) => $"Vetoable upgraded its tables from schema version {from} to {from + 1}.";

    private static async Task<string> ScriptOf(Shop app)
    {
        using var scope = app.Services.CreateScope();
        return await VetoableUpgrade.ScriptAsync(scope.ServiceProvider.GetRequiredService<ShopDb>());
    }

    [Theory, MemberData(nameof(Cases))]
    public async Task A_database_stamped_one_version_back_upgrades(Provider p, int from)
    {
        await using var rig = await UpgradeRig.BuildAsync(from, dbs.Fresh(p));
        await using var app = rig.Start();
        Assert.Equal(from, UpgradeRig.Stamp(app));
        Assert.Equal(from >= 7, app.Query(db => UpgradeRig.HasColumn(db, "Audit", "HashVersion"))); // version 7 has it already
        await UpgradeRig.StartAsync(app);
        Assert.Equal(Enumerable.Range(from, VetoableSchemaRow.Current - from).Select(Upgraded), UpgradeRig.Notes(app).Where(n => n.StartsWith("Vetoable upgraded")));
        await rig.AssertUpgradedAsync(app);
        await UpgradeRig.StartAsync(app); // the next start has nothing to do
        Assert.Equal(VetoableSchemaRow.Current - from, UpgradeRig.Notes(app).Count(n => n.StartsWith("Vetoable upgraded")));
        // Rows an older instance wrote after the upgrade have no action name: the next start fills them (no scan: the index seeks the empty value).
        app.Query(db => db.Set<ChangeSetRow>().ExecuteUpdate(s => s.SetProperty(r => r.ActionName, "").SetProperty(r => r.AgentId, (string?)null)));
        await UpgradeRig.StartAsync(app);
        rig.AssertFilled(app);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_step_7_to_8_fills_the_instruction_index_from_the_stored_json_and_the_filter_then_finds_the_suggestions(Provider p)
    {
        var use = dbs.Fresh(p);
        var used = new[] { new InstructionRef("lessons", "l1", 1), new InstructionRef("lessons", "l1", 2), new InstructionRef("lessons", "l2", 1) };
        await using var shop = new Shop(useDatabase: use); // apps on one database are disposed together at the end: the first one disposed drops it
        var agent = Principal.Human("sam").Via(Principal.Agent("agent:mcp"));
        var one = (await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "with" }), agent, InitiatorKind.Agent, options: new ProposeOptions { Instructions = used })).Id;
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "without" }), agent, InitiatorKind.Agent);
        var before = shop.Query(db => db.Set<ChangeSetInstructionRow>().AsNoTracking().AsEnumerable().Select(r => (r.ChangeSetId, r.Source, r.InstructionId, r.Version)).Order().ToList());
        Assert.Equal(3, before.Count); // written at insert
        // The stored JSON as other writers and older versions left it (ADR 0026 point 31): refs that differ by case, ones the index cannot hold (an accent, outside the BMP, too long,
        // a space), and "Instructions": null on the other suggestion. The step reads them all with the same rule as the store and does not raise.
        var odd = new[] { ("lessons", "L1", 1), ("Lessons", "l2", 1), ("lessons", "le\u00e7on", 1), ("lessons", "\U0001F600", 1), ("lessons", new string('a', 300), 1), ("lessons", "has space", 1) };
        string Patch(string json, Func<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonNode?> instructions)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
            node["Origin"]!.AsObject()["Instructions"] = instructions(node);
            return node.ToJsonString();
        }
        shop.Query(db =>
        {
            foreach (var row in db.Set<ChangeSetRow>().ToList())
                row.Json = Patch(row.Json, _ => row.Id == one
                    ? new System.Text.Json.Nodes.JsonArray(used.Select(i => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["Source"] = i.Source, ["Id"] = i.Id, ["Version"] = i.Version })
                        .Concat(odd.Select(o => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["Source"] = o.Item1, ["Id"] = o.Item2, ["Version"] = o.Item3 })).ToArray())
                    : null);
            return db.SaveChanges();
        });
        await FrozenSchemas.ReplaceTablesAsync(7, use); // the table is not there in version 7
        await using var app = new Shop(useDatabase: use, seed: false);
        Assert.Equal(7, UpgradeRig.Stamp(app));
        Assert.False(app.Query(db => UpgradeRig.HasIndex(db, "IX_ChangeSetInstructions_Source_InstructionId", "ChangeSetInstructions")));
        await UpgradeRig.StartAsync(app);
        Assert.Equal(VetoableSchemaRow.Current, UpgradeRig.Stamp(app));
        Assert.Contains("Vetoable upgraded its tables from schema version 7 to 8.", UpgradeRig.Notes(app));
        Assert.Equal(before, app.Query(db => db.Set<ChangeSetInstructionRow>().AsNoTracking().AsEnumerable().Select(r => (r.ChangeSetId, r.Source, r.InstructionId, r.Version)).Order().ToList()));
        Assert.True(app.Query(db => UpgradeRig.HasIndex(db, "IX_ChangeSetInstructions_Source_InstructionId", "ChangeSetInstructions")));
        var store = app.Services.GetRequiredService<IChangeSetStore>();
        var statuses = Enum.GetValues<ChangeSetStatus>();
        Assert.Equal([one], (await store.ListPageAsync(new ChangeSetPageQuery(statuses, 10) with { InstructionSource = "lessons", InstructionId = "l2" }, default)).Select(c => c.Id));
        Assert.Equal(2, (await store.ListPageAsync(new ChangeSetPageQuery(statuses, 10), default)).Count);
        Assert.Empty(await ((IStoredCopies)store).CheckCopiesAsync(app.Query(db => db.Set<ChangeSetRow>().Select(r => r.Id).ToList()), default)); // the stored-copy check expects the same rows: no false finding for what the index cannot hold
        app.Query(db => db.Set<ChangeSetInstructionRow>().ExecuteDelete()); // an index that lost its rows is named
        Assert.Contains((await AuditVerifier.VerifyAllAsync(store, default)).Problems, x => x.Text.Contains("instruction index"));
    }

    [Theory, MemberData(nameof(Cases))]
    public async Task Two_instances_starting_at_once_run_each_step_once_and_neither_fails(Provider p, int from)
    {
        await using var rig = await UpgradeRig.BuildAsync(from, dbs.Fresh(p));
        await using var first = rig.Start();
        await using var second = rig.Start();
        // Both have read the old stamp before either tries: the race is real, not a lucky order.
        int arrived = 0;
        var together = new TaskCompletionSource();
        VetoableUpgrade.BeforeStep.Value = async _ =>
        {
            if (Interlocked.Increment(ref arrived) == 2) together.SetResult();
            await Task.WhenAny(together.Task, Task.Delay(TimeSpan.FromSeconds(20)));
        };
        try { await Task.WhenAll(UpgradeRig.StartAsync(first), UpgradeRig.StartAsync(second)); }
        finally { VetoableUpgrade.BeforeStep.Value = null; }
        Assert.True(together.Task.IsCompletedSuccessfully);
        Assert.Equal(VetoableSchemaRow.Current - from, UpgradeRig.Notes(first).Concat(UpgradeRig.Notes(second)).Count(n => n.StartsWith("Vetoable upgraded")));
        await rig.AssertUpgradedAsync(first);
    }

    [Theory, MemberData(nameof(Cases))]
    public async Task A_crash_after_the_step_and_before_the_stamp_leaves_the_old_schema_and_the_next_start_completes(Provider p, int from)
    {
        await using var rig = await UpgradeRig.BuildAsync(from, dbs.Fresh(p));
        await using var app = rig.Start();
        VetoableUpgrade.BeforeEnd.Value = _ => throw new IOException("the process died");
        try { await Assert.ThrowsAsync<IOException>(() => UpgradeRig.StartAsync(app)); }
        finally { VetoableUpgrade.BeforeEnd.Value = null; }
        Assert.Equal(from, UpgradeRig.Stamp(app)); // the stamp and the step went together: neither is there
        Assert.Equal(from >= 7, app.Query(db => UpgradeRig.HasColumn(db, "Audit", "HashVersion"))); // version 7 has it already
        await UpgradeRig.StartAsync(app);
        await rig.AssertUpgradedAsync(app);
    }

    [Theory, MemberData(nameof(Cases))]
    public async Task A_newer_stamp_stops_the_app_and_nothing_is_written(Provider p, int from)
    {
        await using var rig = await UpgradeRig.BuildAsync(from, dbs.Fresh(p));
        await using var app = rig.Start();
        UpgradeRig.SetStamp(app, VetoableSchemaRow.Current + 1);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpgradeRig.StartAsync(app));
        Assert.Contains($"schema version {VetoableSchemaRow.Current + 1}, which is newer", ex.Message);
        Assert.Contains("does not start", ex.Message);
        Assert.Equal(VetoableSchemaRow.Current + 1, UpgradeRig.Stamp(app));
        Assert.Equal(from >= 7, app.Query(db => UpgradeRig.HasColumn(db, "Audit", "HashVersion"))); // version 7 has it already
    }

    [Theory, MemberData(nameof(Cases))]
    public async Task With_UpgradeTables_off_an_older_stamp_stops_and_names_the_script_which_then_does_the_same_work(Provider p, int from)
    {
        await using var rig = await UpgradeRig.BuildAsync(from, dbs.Fresh(p));
        await using var app = rig.Start(v => v.Options = v.Options with { UpgradeTables = false });
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpgradeRig.StartAsync(app));
        Assert.Contains("UpgradeTables is off", ex.Message);
        Assert.Contains("vetoable upgrade --script", ex.Message);
        Assert.DoesNotContain("drop", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(from, UpgradeRig.Stamp(app));
        Assert.Equal(from >= 7, app.Query(db => UpgradeRig.HasColumn(db, "Audit", "HashVersion"))); // version 7 has it already // printing the SQL changed nothing either

        var script = await ScriptOf(app);
        Assert.Contains($"from schema version {from} to {VetoableSchemaRow.Current}", script);
        Assert.Equal(from, UpgradeRig.Stamp(app));
        app.Query(db => // what a DBA does: runs the script as it is, once
        {
            using var command = db.Database.GetDbConnection().CreateCommand();
            db.Database.OpenConnection();
            command.CommandText = script;
            return command.ExecuteNonQuery();
        });
        await UpgradeRig.StartAsync(app); // starts, with UpgradeTables still off
        Assert.DoesNotContain(UpgradeRig.Notes(app), n => n.StartsWith("Vetoable upgraded")); // the app ran no step: the script did
        await rig.AssertUpgradedAsync(app);
        Assert.Contains("Nothing to run", await ScriptOf(app));
    }
}
