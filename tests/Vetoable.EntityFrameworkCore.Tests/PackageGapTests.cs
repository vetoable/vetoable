using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0026 points 19 to 22, 25 and 26: what the first package found missing, tested with the fake package (test code).</summary>
public static class PackageClash { public sealed class Order { public int Id { get; set; } } }

public class PackageGapTests
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus");

    private static Shop Make() => new(extra: s => s.AddVetoablePackage(new FakePackage(1)), configureVetoable: v => v.AddPackageActions<FakeActions>("fake"));

    private static ActionCall About(Shop shop, string topic, int id = 1) => shop.Actions.Call("fake.notes.about", new { id, topic, text = "t" + id });

    // ---- 19: the resource of a named right -----------------------------------------------------------------------------

    [Fact]
    public async Task A_person_with_the_right_for_one_resource_cannot_propose_or_approve_the_package_action_about_another()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        shop.Auth.RightResources["jordan"] = ["orders.hold", "orders.refund"]; // may write about both
        shop.Auth.RightResources["priya"] = ["orders.hold"]; // may decide only about holds
        shop.Auth.RightResources["marcus"] = ["orders.refund"];

        var hold = await shop.Vetoable.ProposeAsync(About(shop, "orders.hold", 1), Jordan, InitiatorKind.Human);
        var refund = await shop.Vetoable.ProposeAsync(About(shop, "orders.refund", 2), Jordan, InitiatorKind.Human);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(refund.Id, Priya)); // her right is for holds
        Assert.False(await shop.Vetoable.MayApproveAsync(Priya, refund));
        Assert.True(await shop.Vetoable.MayApproveAsync(Priya, hold));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(hold.Id, Priya)).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(refund.Id, Marcus)).Status);

        // The author only writes about what the right covers for them.
        shop.Auth.RightResources["jordan"] = ["orders.hold"];
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(About(shop, "orders.refund", 3), Jordan, InitiatorKind.Human));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.PreviewAsync(About(shop, "orders.refund", 3), Jordan));
        // Every question the core asked for those actions carried the argument, never the action's name.
        var asked = shop.Auth.AskedRights.Where(a => a.Right == "lessons.manage").ToList();
        Assert.All(asked, a => Assert.Contains(a.Resource, new[] { "orders.hold", "orders.refund" }));
    }

    [Fact]
    public async Task The_right_is_asked_again_at_apply_with_the_resource_of_the_call_and_a_right_lost_meanwhile_ends_it()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        shop.Auth.RightResources["jordan"] = ["orders.hold"];
        shop.Auth.RightResources["priya"] = ["orders.hold"];
        var cs = await shop.Vetoable.ProposeAsync(About(shop, "orders.hold"), Jordan, InitiatorKind.Human);
        while (shop.Auth.AskedRights.TryDequeue(out _)) { }
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        var asked = shop.Auth.AskedRights.ToList();
        Assert.Contains(("jordan", "lessons.manage", "orders.hold"), asked); // the author, again, at apply
        Assert.True(asked.Count(a => a.Person == "priya" && a.Resource == "orders.hold") >= 2); // at the decision and at the apply
        Assert.DoesNotContain(asked, a => a.Resource == "fake.notes.about");

        shop.Auth.RightResources["jordan"] = ["orders.hold"];
        var second = await shop.Vetoable.ProposeAsync(About(shop, "orders.hold", 2), Jordan, InitiatorKind.Human);
        shop.Auth.RightResources["jordan"] = ["orders.refund"]; // the author's right moved to another resource before the decision
        var ended = await shop.Vetoable.ApproveAsync(second.Id, Priya);
        Assert.Equal(ChangeSetStatus.Failed, ended.Status);
        Assert.Empty(shop.Query(db => db.Set<FakeNote>().Where(n => n.Id == 2).ToList()));
    }

    // ---- 29: one question for a package action's right, at every stage -----------------------------------------------

    private static Shop Slow() => new(autoApply: false, extra: s => s.AddVetoablePackage(new FakePackage(1)), configureVetoable: v => v.AddPackageActions<FakeActions>("fake"));

    private static ActionCall Add(Shop shop, int id = 1) => shop.Actions.Call("fake.notes.add", new { id, text = "x" });

    [Fact]
    public async Task A_host_that_denies_every_question_of_its_own_still_serves_a_package_action_by_its_named_right_at_propose_approve_and_apply()
    {
        await using var shop = Slow();
        shop.Auth.Rights.Add("lessons.manage");
        shop.Auth.Revoked.UnionWith(["jordan", "priya"]); // the host's CanProposeAsync, CanApproveAsync and CanReadAsync all say no: it has never heard of the action
        var cs = await shop.Vetoable.ProposeAsync(Add(shop), Jordan, InitiatorKind.Human);
        var approved = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Approved, approved.Status);
        var done = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, done.StatusReason); // before: Failed, "no longer has the right", the host's question
        Assert.Equal("x", shop.Query(db => db.Set<FakeNote>().Single().Text));
    }

    [Fact]
    public async Task An_author_who_loses_the_named_right_between_approval_and_apply_ends_failed_and_nothing_is_written()
    {
        await using var shop = Slow();
        shop.Auth.Rights.Add("lessons.manage");
        var cs = await shop.Vetoable.ProposeAsync(Add(shop), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        shop.Auth.RightResources["jordan"] = ["elsewhere"]; // her right is for another resource now; the same as losing it
        var done = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Failed, done.Status);
        Assert.Contains("no longer has the right", done.StatusReason);
        Assert.Empty(shop.Query(db => db.Set<FakeNote>().ToList()));
    }

    [Fact]
    public async Task The_right_for_another_resource_is_refused_at_propose_and_fails_at_apply()
    {
        await using var shop = Slow();
        shop.Auth.Rights.Add("lessons.manage");
        shop.Auth.RightResources["jordan"] = ["orders.hold"];
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(About(shop, "orders.refund"), Jordan, InitiatorKind.Human));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.PreviewAsync(About(shop, "orders.refund"), Jordan));
        var cs = await shop.Vetoable.ProposeAsync(About(shop, "orders.hold"), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        shop.Auth.RightResources["jordan"] = ["orders.refund"];
        Assert.Equal(ChangeSetStatus.Failed, (await shop.Vetoable.ApplyAsync(cs.Id, Priya)).Status);
    }

    [Fact]
    public async Task A_host_that_says_yes_to_everything_cannot_give_a_package_action_a_right_the_named_one_withholds()
    {
        await using var shop = Slow(); // AllowAll's CanProposeAsync and CanApproveAsync say yes to every person
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(Add(shop), Jordan, InitiatorKind.Human));
        shop.Auth.Rights.Add("lessons.manage");
        var cs = await shop.Vetoable.ProposeAsync(Add(shop), Jordan, InitiatorKind.Human);
        shop.Auth.Rights.Clear();
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(cs.Id, Priya)); // the host's yes does not approve
    }

    [Fact]
    public async Task An_apps_own_action_is_unchanged_the_hosts_question_is_asked_at_propose_and_at_apply()
    {
        await using var shop = Slow();
        ActionCall Hold(int order) => shop.Actions.Call("orders.hold", new { orderId = order, note = "x" });
        shop.Auth.Revoked.Add("jordan");
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(Hold(1048), Jordan, InitiatorKind.Human)); // the host says no at propose
        shop.Auth.Revoked.Clear();
        var cs = await shop.Vetoable.ProposeAsync(Hold(1048), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        shop.Auth.Revoked.Add("jordan");
        var done = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Failed, done.Status); // and at apply
        Assert.Contains("no longer has the right", done.StatusReason);
    }

    [Fact]
    public async Task An_agent_or_a_person_through_an_agent_is_refused_for_a_package_action_at_propose_approve_and_apply()
    {
        await using var shop = Slow();
        shop.Auth.Rights.Add("lessons.manage");
        var agent = Principal.Agent("agent:notes");
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(Add(shop), agent, InitiatorKind.Agent));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(Add(shop), Jordan.Via(agent), InitiatorKind.Agent));
        var cs = await shop.Vetoable.ProposeAsync(Add(shop), Jordan, InitiatorKind.Human);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(cs.Id, agent));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(cs.Id, Priya.Via(agent)));
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ApplyAsync(cs.Id, agent));
        Assert.Equal(ChangeSetStatus.Approved, (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default))!.Status); // nothing was applied
    }

    [Fact]
    public async Task With_no_resource_declared_the_resource_is_the_actions_name_as_before_and_a_missing_argument_refuses_the_call()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.add", new { id = 1, text = "x" }), Jordan, InitiatorKind.Human);
        Assert.Contains(("jordan", "lessons.manage", "fake.notes.add"), shop.Auth.AskedRights);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        Assert.Contains(("priya", "lessons.manage", "fake.notes.add"), shop.Auth.AskedRights);

        var before = shop.Auth.AskedRights.Count;
        var ex = await Assert.ThrowsAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.CallJson("fake.notes.about", "{\"id\":5,\"text\":\"x\"}"), Jordan, InitiatorKind.Human));
        Assert.Contains("needs the argument", ex.Message);
        foreach (var bad in new[] { "{\"id\":5,\"topic\":\"\",\"text\":\"x\"}", "{\"id\":5,\"topic\":null,\"text\":\"x\"}", "{\"id\":5,\"topic\":true,\"text\":\"x\"}" })
            await Assert.ThrowsAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.CallJson("fake.notes.about", bad), Jordan, InitiatorKind.Human));
        Assert.Equal(before, shop.Auth.AskedRights.Count); // the right is never asked without a resource for an action that declared one
    }

    [Fact]
    public async Task An_enum_resource_is_one_form_the_name_however_the_call_was_serialised()
    {
        await using var shop = Make();
        var r = shop.Actions;
        Assert.Equal("Hold", r.ResourceOf(r.Call("fake.notes.kind", new { id = 1, kind = FakeKind.Hold }))); // JsonSerializer writes the number
        Assert.Equal("Refund", r.ResourceOf(r.Call("fake.notes.kind", new { id = 1, kind = "Refund" }))); // a name
        Assert.Equal("Refund", r.ResourceOf(r.CallJson("fake.notes.kind", "{\"id\":1,\"kind\":1}"))); // a number
        Assert.Equal("Hold", r.ResourceOf(r.CallJson("fake.notes.kind", "{\"id\":1,\"kind\":\"0\"}"))); // a number as text
        Assert.Null(r.ResourceOf(r.CallJson("fake.notes.kind", "{\"id\":1,\"kind\":7}"))); // names no member: never asked
        Assert.Null(r.ResourceOf(r.CallJson("fake.notes.kind", "{\"id\":1,\"kind\":\"Nope\"}")));
        // So a right given for "Hold" covers the call whichever way it came.
        shop.Auth.Rights.Add("lessons.manage");
        shop.Auth.RightResources["jordan"] = ["Hold"];
        await shop.Vetoable.ProposeAsync(r.Call("fake.notes.kind", new { id = 1, kind = FakeKind.Hold }), Jordan, InitiatorKind.Human);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(r.CallJson("fake.notes.kind", "{\"id\":2,\"kind\":1}"), Jordan, InitiatorKind.Human));
        Assert.All(shop.Auth.AskedRights.Where(a => a.Right == "lessons.manage"), a => Assert.Contains(a.Resource, new[] { "Hold", "Refund" }));
    }

    private sealed class ClashPackage : IVetoablePackage, IVetoablePackageSchema
    {
        public string PackageId => "clash";
        public string Name => "Clash";
        public string Version => "1";
        public IReadOnlyList<string> Features => [];
        public IReadOnlyList<string> Rights => ["lessons.manage"];
        public int SchemaVersion => 1;
        public IReadOnlyList<PackageStep> Steps => [];
        public IReadOnlyList<Type> ActionServices => [];
        public void Map(Microsoft.EntityFrameworkCore.ModelBuilder b) => b.Entity<PackageClash.Order>(e => { e.ToTable("clash_Orders", "vetoable"); e.HasKey(x => x.Id); });
    }

    [Fact]
    public async Task A_package_entity_with_the_short_name_of_an_app_entity_stops_the_app_before_its_rows_could_borrow_the_apps_rules()
    {
        // The shop's own entity is Order; a package class with the same short name, even marked technical, never reaches the map.
        var ex = Assert.ThrowsAny<Exception>(() => new Shop(extra: s => s.AddVetoablePackage(new ClashPackage()), seed: false));
        Assert.Contains("short name 'Order'", (ex.InnerException ?? ex).Message);
    }

    private sealed class NoSuchArgument { [AgentAction("fake.x.one")] [ActionRight("lessons.manage", ResourceArgument = "nope")] public Task One(int id) => Task.CompletedTask; }
    private sealed class BadType { [AgentAction("fake.x.two")] [ActionRight("lessons.manage", ResourceArgument = "when")] public Task Two(DateTime when) => Task.CompletedTask; }
    private sealed class Dup { [AgentAction("fake.x.three")] [ActionRight("lessons.manage", ResourceArgument = "id")] public Task Three(Guid id) => Task.CompletedTask; }

    [Fact]
    public void A_resource_argument_must_be_a_parameter_of_the_method_and_a_plain_value()
    {
        Assert.Contains("not a parameter", Assert.Throws<InvalidOperationException>(() => new ActionRegistry([], null, [(typeof(NoSuchArgument), "fake")])).Message);
        Assert.Contains("string, a Guid, an integer or an enum", Assert.Throws<InvalidOperationException>(() => new ActionRegistry([], null, [(typeof(BadType), "fake")])).Message);
        var ok = new ActionRegistry([], null, [(typeof(Dup), "fake")]);
        var id = Guid.NewGuid();
        Assert.Equal(id.ToString(), ok.ResourceOf(ok.Call("fake.x.three", new { id })));
    }

    // ---- 20: the suggestion an action runs under -----------------------------------------------------------------------

    [Fact]
    public async Task An_action_sees_nothing_in_the_dry_run_and_the_change_set_id_and_approvers_at_apply_and_a_varying_field_carries_the_id_without_making_the_change_stale()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.stamp", new { id = 41, text = "stamped" }), Jordan, InitiatorKind.Human);
        Assert.Equal((null, Array.Empty<string>()), FakeActions.Seen[(41, ExecutionMode.DryRun)]); // the suggestion does not exist yet
        var made = cs.Diff.Changes.Single().Fields.Single(f => f.Field == "MadeUnder");
        Assert.Equal(VolatileColumns.Placeholder, made.After); // shown as set when applied; and not in the fingerprint

        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, done.StatusReason); // the dry run wrote Guid.Empty, the apply the id: the same change
        var (id, approvers) = FakeActions.Seen[(41, ExecutionMode.Apply)];
        Assert.Equal(cs.Id, id);
        Assert.Equal(["priya"], approvers);
        Assert.Equal(cs.Id, shop.Query(db => db.Set<FakeNote>().Single(n => n.Id == 41).MadeUnder)); // "the suggestion that approved it"
        Assert.Equal(cs.Id.ToString(), done.AppliedDiff!.Changes.Single().Fields.Single(f => f.Field == "MadeUnder").After); // the applied diff keeps the real value
        // A preview (a dry run again) sees none of it and writes nothing.
        await shop.Vetoable.PreviewAsync(shop.Actions.Call("fake.notes.stamp", new { id = 42, text = "again" }), Jordan);
        Assert.Equal((null, Array.Empty<string>()), FakeActions.Seen[(42, ExecutionMode.DryRun)]);
        Assert.Empty(shop.Query(db => db.Set<FakeNote>().Where(n => n.Id == 42).ToList()));
    }

    [Fact]
    public async Task A_value_only_known_at_apply_in_a_field_not_declared_as_varying_ends_the_change_as_stale_and_writes_nothing()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.undeclared", new { id = 51 }), Jordan, InitiatorKind.Human);
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Stale, done.Status);
        Assert.Empty(shop.Query(db => db.Set<FakeNote>().Where(n => n.Id == 51).ToList()));
    }

    [Fact]
    public async Task An_action_records_who_approved_in_its_own_audit_entry_inside_the_apply_and_only_the_stores_rows_are_counted_apart()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.audited", new { id = 61 }), Jordan, InitiatorKind.Human);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        Assert.Empty(await store.GetAuditAsync(FakeActions.StampSubject(61), default)); // the dry run's entry was rolled back with it
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, done.StatusReason);
        var entry = Assert.Single(await store.GetAuditAsync(FakeActions.StampSubject(61), default));
        Assert.Contains(cs.Id.ToString(), entry.PayloadJson);
        Assert.Contains("priya", entry.PayloadJson);
        // Counted: what the store itself sent, by table, the moment the append ended (the entry inserted and sealed, its head counted and moved);
        // the action's own note written after it adds nothing to that count.
        var counted = FakeActions.Counted[61];
        Assert.Equal(4, counted.Values.Sum());
        Assert.All(counted.Values, n => Assert.Equal(2, n));
        Assert.Equal(2, counted.Count);
        Assert.Equal(counted, FakeActions.After[61]);
        Assert.True((await AuditVerifier.VerifyAllAsync(store, default)).Intact);
    }

    [Fact]
    public async Task The_execution_context_has_no_setter_for_the_values_a_package_could_use_to_widen_anything()
    {
        await using var shop = Make();
        foreach (var name in new[] { nameof(VetoableExecutionContext.ChangeSetId), nameof(VetoableExecutionContext.ApprovedBy) })
            Assert.False(typeof(VetoableExecutionContext).GetProperty(name)!.SetMethod?.IsPublic ?? false); // read only for a package
        using var scope = shop.Services.CreateScope();
        var outside = scope.ServiceProvider.GetRequiredService<VetoableExecutionContext>();
        Assert.Null(outside.ChangeSetId); // and nothing outside a run
        Assert.Empty(outside.ApprovedBy);
    }

    // ---- 22: listing the actions ----------------------------------------------------------------------------------------

    [Fact]
    public async Task The_catalog_lists_every_action_with_label_category_and_whether_it_belongs_to_a_package()
    {
        await using var shop = Make();
        var catalog = shop.Services.GetRequiredService<IActionCatalog>();
        var all = catalog.List();
        var note = Assert.Single(all, a => a.Name == "fake.notes.add");
        Assert.Equal(("Add a note", ActionCategory.Ordinary, true, "fake"), (note.Label, note.Category, note.IsPackageAction, note.PackageId));
        var hold = Assert.Single(all, a => a.Name == "orders.hold");
        Assert.False(hold.IsPackageAction);
        Assert.Null(hold.PackageId);
        Assert.Equal(all.OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => a.Name), all.Select(a => a.Name)); // stable order
        Assert.Contains(all, a => a.Name == "refunds.issue" && a.Category == ActionCategory.Money);
        Assert.Null(shop.Services.GetRequiredService<SemanticModel>().Action("fake.notes.add")); // describe_model still leaves it out
    }

    // ---- 25: the seam numbers are not copied into a package's build -----------------------------------------------------

    [Fact]
    public void The_seam_numbers_are_not_constants_so_a_package_compares_against_the_running_core()
    {
        foreach (var name in new[] { nameof(VetoableSeam.Breaking), nameof(VetoableSeam.Additive) })
        {
            var field = typeof(VetoableSeam).GetField(name, BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(field);
            Assert.False(field.IsLiteral, $"{name} is a const: a package would read the value of its own build");
            Assert.True(field.IsInitOnly);
        }
        Assert.Empty(typeof(VetoableSeam).GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy).Where(f => f.IsLiteral));
        Assert.Equal(3, VetoableSeam.Additive);
        VetoableSeam.Require("fake", 1, 3);
        Assert.Throws<InvalidOperationException>(() => VetoableSeam.Require("fake", 1, 4));
    }

    // ---- 26: the seat belt ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ALTER TABLE \"vetoable\".\"pro_x\" ALTER \"i\" TYPE bigint")] // PostgreSQL: COLUMN is optional
    [InlineData("alter table pro_x alter i type bigint")]
    [InlineData("ALTER TABLE pro_x   ALTER  COLUMN i SET DEFAULT 1")]
    [InlineData("UPDATE pro_x SET i = 1 OUTPUT inserted.i INTO pro_y")]
    [InlineData("UPDATE pro_x SET i = 1 OUTPUT inserted.i")]
    [InlineData("INSERT INTO pro_x (i) OUTPUT inserted.i INTO pro_y SELECT 1")]
    [InlineData("UPDATE pro_x SET i = (SELECT 1 INTO pro_y)")]
    [InlineData("INSERT INTO pro_x (i) SELECT i INTO pro_y FROM pro_z")]
    public void The_seat_belt_also_refuses_postgresql_alter_without_column_and_sql_server_output_into_another_table(string sql) =>
        Assert.NotNull(PackageTables.WhyRefused("pro", sql));

    [Theory]
    [InlineData("INSERT INTO pro_x (i) SELECT i FROM pro_z")]
    [InlineData("ALTER TABLE pro_x ADD COLUMN i int NULL")]
    [InlineData("UPDATE pro_x SET i = 1 WHERE i IS NULL")]
    public void And_still_lets_the_ordinary_statements_of_a_step_through(string sql) => Assert.Null(PackageTables.WhyRefused("pro", sql));
}
