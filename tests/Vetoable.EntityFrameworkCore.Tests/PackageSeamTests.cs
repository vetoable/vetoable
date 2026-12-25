using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0026: the rules a package meets at registration, the named rights, the seam version, and the public surface packages stand on.</summary>
public class PackageSeamTests
{
    private sealed class Info(string id, params string[] rights) : IVetoablePackage
    {
        public string PackageId => id;
        public string Name => "x";
        public string Version => "1";
        public IReadOnlyList<string> Features => [];
        public IReadOnlyList<string> Rights => rights;
    }

    [Theory]
    [InlineData("")]
    [InlineData("P")]
    [InlineData("1pro")]
    [InlineData("pro-x")]
    [InlineData("a")]
    [InlineData("averyveryveryverylongpackageid")]
    public void A_package_id_is_two_to_24_lower_case_letters_and_digits_starting_with_a_letter(string id) =>
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoablePackage(new Info(id)));

    [Fact]
    public void Rights_are_named_like_lessons_manage_and_a_package_is_registered_once()
    {
        foreach (var bad in new[] { "manage", "Lessons.manage", "lessons.", "lessons.a b" })
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoablePackage(new Info("pro", bad)));
        var services = new ServiceCollection().AddVetoablePackage(new Info("pro", "lessons.manage", "trial.create"));
        Assert.Throws<InvalidOperationException>(() => services.AddVetoablePackage(new Info("pro")));
        Assert.Single(services.BuildServiceProvider().GetServices<IVetoablePackage>());
    }

    [Fact]
    public void A_package_with_tables_has_exactly_one_step_per_version_after_the_first_in_order()
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoablePackage(new FakePackage(0)));
        var services = new ServiceCollection().AddVetoablePackage(new FakePackage(2));
        Assert.NotNull(services.BuildServiceProvider().GetService<IVetoablePackageSchema>());
    }

    private static DefaultVetoableAuthorizer Auth(params (string, string)[] config) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(config.Select(c => new KeyValuePair<string, string?>(c.Item1, c.Item2))).Build());

    [Fact]
    public async Task A_named_right_is_false_until_the_host_lists_a_person_and_never_true_for_an_agent()
    {
        var closed = Auth();
        Assert.False(await closed.CanAsync(Principal.Human("priya"), "lessons.manage", null, default));
        var open = Auth(("Vetoable:Rights:lessons.manage:0", "priya"), ("Vetoable:Rights:learning.switch", "priya,marcus"));
        Assert.True(await open.CanAsync(Principal.Human("priya"), "lessons.manage", "orders.hold", default));
        Assert.True(await open.CanAsync(Principal.Human("marcus"), "learning.switch", null, default)); // a comma list too
        Assert.False(await open.CanAsync(Principal.Human("marcus"), "lessons.manage", null, default)); // only the right it is listed for
        Assert.False(await open.CanAsync(Principal.Human("priya").Via(Principal.Agent("agent:assistant")), "lessons.manage", null, default));
        Assert.False(await open.CanAsync(Principal.Agent("priya"), "lessons.manage", null, default));
        // The right of the core is not reachable through a name: approving stays the approvers' list.
        Assert.False(await open.CanAsync(Principal.Human("priya"), "vetoable.approve", null, default));
        IVetoableAuthorizer custom = new AllowAll();
        Assert.False(await custom.CanAsync(Principal.Human("priya"), "lessons.manage", null, default)); // a host's own authorizer needs no change
    }

    [Fact]
    public void The_seam_is_two_numbers_the_breaking_one_must_match_and_the_additive_one_must_be_at_least_what_the_package_needs()
    {
        VetoableSeam.Require("pro", VetoableSeam.Breaking, VetoableSeam.Additive);
        VetoableSeam.Require("pro", VetoableSeam.Breaking); // needs nothing beyond the first level
        Assert.Contains("Update the package", Assert.Throws<InvalidOperationException>(() => VetoableSeam.Require("pro", VetoableSeam.Breaking - 1)).Message);
        Assert.Contains("Update Vetoable", Assert.Throws<InvalidOperationException>(() => VetoableSeam.Require("pro", VetoableSeam.Breaking + 1)).Message);
        Assert.Contains("needs extension level", Assert.Throws<InvalidOperationException>(() => VetoableSeam.Require("pro", VetoableSeam.Breaking, VetoableSeam.Additive + 1)).Message); // a newer package on an older core
    }

    [Theory]
    [InlineData("audit")] [InlineData("meta")] [InlineData("events")] [InlineData("records")] [InlineData("agents")] [InlineData("changesets")]
    [InlineData("ui")] [InlineData("health")] [InlineData("console")] [InlineData("packages")]
    public void A_package_id_may_not_be_a_route_of_the_core(string id)
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoablePackage(new Info(id)));
        Assert.False(VetoablePackageRules.IsValidId(id));
        Assert.True(VetoablePackageRules.IsValidId("pro"));
    }

    [Fact]
    public async Task The_origin_is_stored_in_one_pinned_shape_and_nothing_computed_leaks_into_stored_or_hashed_json()
    {
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        Assert.Equal("{\"IsTrial\":true,\"Instructions\":[{\"Source\":\"lessons\",\"Id\":\"l1\",\"Version\":2}],\"RunId\":\"r1\",\"Trigger\":null,\"CausedBy\":null}",
            System.Text.Json.JsonSerializer.Serialize(new ChangeSetOrigin { IsTrial = true, Instructions = [new InstructionRef("lessons", "l1", 2)], RunId = "r1" }, options));
        Assert.Equal("{\"IsTrial\":false,\"Instructions\":[],\"RunId\":null,\"Trigger\":null,\"CausedBy\":null}", System.Text.Json.JsonSerializer.Serialize(ChangeSetOrigin.None, options));
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "x" }), Principal.Human("jordan"), InitiatorKind.Human,
            options: new ProposeOptions { IsTrial = true, RunId = "r1" });
        var json = shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id).Json);
        Assert.Contains("\"Origin\":{\"IsTrial\":true,\"Instructions\":[],\"RunId\":\"r1\",\"Trigger\":null,\"CausedBy\":null}", json);
        Assert.DoesNotContain("IsNone", json);
        Assert.DoesNotContain("ApproveCount", json); // nothing computed is stored (finding 17): not the count of approvals,
        Assert.DoesNotContain("IsEmpty", json);      // nor whether the diff is empty
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(json, "IsTrial").Count); // only inside Origin: the ChangeSet's own IsTrial is computed
        var proposed = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(cs.Id, default)).Single().PayloadJson;
        Assert.EndsWith(",\"origin\":{\"isTrial\":true,\"instructions\":[],\"runId\":\"r1\",\"trigger\":null,\"causedBy\":null}}", proposed); // the hashed payload has its own pinned shape (ADR 0029 §5)
        Assert.DoesNotContain("IsNone", proposed);
    }

    [Theory]
    [InlineData("CREATE TABLE vetoable.pro_x(i int); DROP SCHEMA vetoable CASCADE")]
    [InlineData("CREATE TABLE pro_x(i int); UPDATE pro_x SET i = 1")]
    [InlineData("CREATE TABLE pro_x(i int);")]
    [InlineData("CREATE TABLE pro_x(i int) -- trailing")]
    [InlineData("CREATE TABLE pro_x(i int /* hidden */)")]
    [InlineData("ALTER TABLE pro_x DROP COLUMN i")]
    [InlineData("alter table pro_x drop column i")]
    [InlineData("ALTER TABLE pro_x ALTER COLUMN i bigint")]
    [InlineData("ALTER TABLE pro_x RENAME TO pro_y")]
    [InlineData("DROP TABLE pro_x")]
    [InlineData("CREATE SCHEMA other")]
    [InlineData("CREATE TABLE pro_x(i int) EXEC('select 1')")]
    [InlineData("EXECUTE sp_something")]
    [InlineData("CREATE TABLE pro_x(i int) DO $$ BEGIN END $$")]
    [InlineData("INSERT INTO pro_x SELECT * FROM x WHERE 1=1 DELETE FROM y")]
    [InlineData("TRUNCATE TABLE pro_x")]
    [InlineData("GRANT ALL ON pro_x TO public")]
    [InlineData("UPDATE \"Orders\" SET \"Status\" = 'x'")]
    [InlineData("UPDATE [dbo].[Orders] SET Status = 'x'")]
    [InlineData("INSERT INTO \"vetoable\".\"Audit\" VALUES (1)")]
    [InlineData("UPDATE \"vetoable\".\"ChangeSets\" SET \"Status\" = 'x'")]
    [InlineData("ALTER TABLE other_x ADD COLUMN i int")]
    [InlineData("CREATE TABLE someone_x(i int)")]
    [InlineData("CREATE INDEX ix ON \"Orders\" (\"Id\")")]
    [InlineData("CREATE TRIGGER t AFTER INSERT ON pro_x BEGIN SELECT 1; END")]
    [InlineData("CREATE VIEW v AS SELECT 1")]
    [InlineData("PRAGMA writable_schema = 1")]
    [InlineData("ATTACH DATABASE 'x' AS y")]
    [InlineData("INSERT INTO pro_x SELECT * FROM \"vetoable\".\"Audit\"")]
    public void A_statement_of_a_step_that_could_reach_more_than_the_packages_own_table_is_refused(string sql) =>
        Assert.NotNull(PackageTables.WhyRefused("pro", sql));

    [Theory]
    [InlineData("CREATE TABLE \"vetoable\".\"pro_Lessons\" (\"Id\" integer NOT NULL, \"Text\" character varying(200) NOT NULL, CONSTRAINT \"PK_pro_Lessons\" PRIMARY KEY (\"Id\"))")]
    [InlineData("CREATE TABLE [vetoable].[pro_Lessons] ([Id] int NOT NULL, [Text] nvarchar(200) NOT NULL)")]
    [InlineData("create table if not exists pro_lessons (id integer)")]
    [InlineData("ALTER TABLE \"vetoable\".\"pro_Lessons\" ADD COLUMN \"Tag\" character varying(50) NULL")]
    [InlineData("ALTER TABLE [vetoable].[pro_Lessons] ADD [Tag] nvarchar(50) NULL")]
    [InlineData("CREATE UNIQUE INDEX \"IX_pro_Lessons_Text\" ON \"vetoable\".\"pro_Lessons\" (\"Text\")")]
    [InlineData("INSERT INTO \"vetoable\".\"pro_Lessons\" (\"Id\", \"Text\") VALUES (1, 'x')")]
    [InlineData("UPDATE `pro_Lessons` SET `Tag` = 'a' WHERE `Tag` IS NULL")]
    public void The_statements_a_step_really_needs_pass(string sql) => Assert.Null(PackageTables.WhyRefused("pro", sql));

    [Theory]
    [InlineData("ALTER TABLE pro_x ADD a int NULL; ALTER TABLE pro_x ADD b int NULL", "a step is one statement at a time (no \";\")")]
    [InlineData("ALTER TABLE pro_x ADD a int NULL -- for later", "a step has no SQL comments")]
    [InlineData("/* for later */ ALTER TABLE pro_x ADD a int NULL", "a step has no SQL comments")]
    [InlineData("ALTER TABLE pro_x ADD a int NULL */", "a step has no SQL comments")]
    [InlineData("drop table pro_x", "it has 'drop', which a step never does")]
    [InlineData("SELECT 1", "a step only creates tables and indexes, alters tables, inserts or updates")]
    [InlineData("INSERT INTO pro_x (i) SELECT i into pro_y FROM pro_z", "it has a second INTO, which would write to another table")]
    [InlineData("update pro_x set i = 1 output inserted.i Into pro_y", "it has 'output', which a step never does")]
    [InlineData("UPDATE pro_x SET i = (SELECT 1 INTO pro_y)", "it has a second INTO, which would write to another table")]
    [InlineData("UPDATE Orders SET Status = 'x'", "its table 'Orders' is not one of the package's ('pro_<Name>')")]
    [InlineData("ALTER TABLE [dbo].[Orders] ADD [Tag] nvarchar(50) NULL", "its table 'Orders' is not one of the package's ('pro_<Name>')")]
    [InlineData("INSERT INTO pro_x SELECT * FROM \"vetoable\".\"audit\"", "it names 'Audit', a table of Vetoable's core")]
    [InlineData("UPDATE pro_x SET i = (SELECT COUNT(*) FROM changesets)", "it names 'ChangeSets', a table of Vetoable's core")]
    public void A_refused_statement_is_told_which_rule_it_broke(string sql, string why) => Assert.Equal(why, PackageTables.WhyRefused("pro", sql));

    [Theory]
    [InlineData("insert into pro_x (i) select i from pro_z")]                 // its own "into" is the target, in any case
    [InlineData("UPDATE PRO_x SET i = 1")]                                    // the package's prefix in any case
    [InlineData("UPDATE pro_Audits SET i = 1 WHERE Outboxes IS NULL")]        // a core table's name inside a longer word is another name
    public void A_rule_is_not_broken_by_the_case_of_a_word_or_by_a_name_that_only_contains_a_core_tables(string sql) => Assert.Null(PackageTables.WhyRefused("pro", sql));

    [Fact]
    public void A_core_event_never_looks_like_a_package_entry_and_a_package_entry_moves_no_version()
    {
        foreach (var core in new[] { "Proposed", "ApprovalAdded", "Approved", "Rejected", "Withdrawn", "Applied", "Expired", "Stale", "Failed", "Reverted", "Reinstated", "ApplyRetryScheduled", "RevertProposed", "Asked", "Answered" })
            Assert.False(PackageAudit.IsPackageEvent(core), core);
        Assert.True(PackageAudit.IsPackageEvent("pro.LessonSwitchedOff"));
        Assert.Equal("pro", PackageAudit.PackageOf("pro.LessonSwitchedOff"));
        Assert.Null(PackageAudit.PackageOf("Approved"));
        Assert.True(AuditEvents.MovesNoVersion("pro.X") && AuditEvents.MovesNoVersion("Asked") && !AuditEvents.MovesNoVersion("Approved"));
    }

    [Fact]
    public async Task The_memory_store_leaves_trial_out_when_asked_and_refuses_to_change_the_origin()
    {
        IChangeSetStore store = new InMemoryChangeSetStore();
        ChangeSet Make(bool trial) => new()
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("sam").Via(Principal.Agent("agent:assistant")), Initiator = InitiatorKind.Agent,
            Action = new ActionCall("orders.hold", "sig", "{}"), Diff = new Diff([new EntityChange("Order", "1", ChangeKind.Modified, [new FieldChange("S", "a", "b")])], []),
            Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = DateTimeOffset.UtcNow, ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1),
            Origin = trial ? new ChangeSetOrigin { IsTrial = true } : ChangeSetOrigin.None,
        };
        var (real, trial) = (Make(false), Make(true));
        foreach (var cs in new[] { real, trial }) await store.InsertAsync(cs, new AuditDraft(cs.Id, "Proposed", "sam", cs.CreatedAtUtc, "{}"), [], default);
        var all = Enum.GetValues<ChangeSetStatus>();
        Assert.Equal([real.Id], (await store.ListPageAsync(new ChangeSetPageQuery(all, 10, ExcludeTrial: true), default)).Select(c => c.Id));
        Assert.Equal(2, (await store.ListPageAsync(new ChangeSetPageQuery(all, 10), default)).Count);
        var window = new SuggestionCountQuery(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(1, (await store.CountSuggestionsAsync(window, default)).Sum(c => c.Count));
        Assert.Equal(2, (await store.CountSuggestionsAsync(window with { IncludeTrial = true }, default)).Sum(c => c.Count));
        var audit = new AuditDraft(trial.Id, "Approved", "priya", DateTimeOffset.UtcNow, "{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.TryUpdateAsync(trial with { Version = 2, Origin = ChangeSetOrigin.None }, 1, audit, [], default));
        Assert.True(await store.TryUpdateAsync(trial with { Version = 2, Status = ChangeSetStatus.Approved }, 1, audit, [], default)); // other changes still go through
    }

    /// <summary>
    /// ADR 0026 §4: these already exist and are enough for what a package needs; they are the extension surface. A test that fails here
    /// means someone removed or renamed one: change the ADR and the seam version in the same pull request.
    /// </summary>
    [Fact]
    public void What_a_package_already_stands_on_is_still_there()
    {
        static MethodInfo? M(Type t, string name) => t.GetMethods().FirstOrDefault(m => m.Name == name);
        Assert.NotNull(typeof(IVetoableEventHandler)); // events, at least once and ordered per change set: automatic switch-off, rule checks, shadow matching
        Assert.NotNull(typeof(OutboxMessage).GetProperty(nameof(OutboxMessage.ChangeSetId))); // the trigger loop guard reads it
        Assert.NotNull(M(typeof(ChangeSetService), nameof(ChangeSetService.PreviewAsync))); // shadow mode
        foreach (var name in new[] { nameof(ChangeSetPageQuery.ActionName), nameof(ChangeSetPageQuery.AnyRecord), nameof(ChangeSetPageQuery.FromUtc), nameof(ChangeSetPageQuery.ToUtc), nameof(ChangeSetPageQuery.ExcludeTrial) })
            Assert.NotNull(typeof(ChangeSetPageQuery).GetProperty(name)); // measuring and shadow matching
        Assert.NotNull(typeof(ISensitiveValues)); // masking reasons
        Assert.NotNull(M(typeof(VetoableBuilder), nameof(VetoableBuilder.AddActions))); // ordinary [AgentAction] methods from any assembly
        Assert.NotNull(typeof(IVetoableAuditLog)); Assert.NotNull(typeof(IVetoableDb)); // 0026 §5.8
    }

    private sealed class ClashPackage(Type entity) : IVetoablePackageSchema
    {
        public string PackageId => "clash";
        public string Name => "x";
        public string Version => "1";
        public IReadOnlyList<string> Features => [];
        public int SchemaVersion => 1;
        public IReadOnlyList<PackageStep> Steps => [];
        public void Map(Microsoft.EntityFrameworkCore.ModelBuilder b) { var e = b.Entity(entity); e.HasKey("Id"); Microsoft.EntityFrameworkCore.RelationalEntityTypeBuilderExtensions.ToTable(e, "clash_Things", "vetoable"); }
    }

    public static class Fake { public sealed class Order { public int Id { get; set; } } public sealed class Thing { public int Id { get; set; } } }
    public static class Other { public sealed class Thing { public int Id { get; set; } } }

    private sealed class TwinsPackage : IVetoablePackageSchema
    {
        public string PackageId => "twins";
        public string Name => "x";
        public string Version => "1";
        public IReadOnlyList<string> Features => [];
        public int SchemaVersion => 1;
        public IReadOnlyList<PackageStep> Steps => [];
        public void Map(Microsoft.EntityFrameworkCore.ModelBuilder b)
        {
            foreach (var (type, table) in new[] { (typeof(Fake.Thing), "twins_A"), (typeof(Other.Thing), "twins_B") })
            {
                var e = b.Entity(type);
                e.HasKey("Id");
                Microsoft.EntityFrameworkCore.RelationalEntityTypeBuilderExtensions.ToTable(e, table, "vetoable");
            }
        }
    }

    [Fact]
    public void Two_entities_of_one_package_with_the_same_short_name_are_refused_too()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => PackageTables.AddModel(new Microsoft.EntityFrameworkCore.ModelBuilder(), new TwinsPackage(), excludeFromMigrations: true));
        Assert.Contains("short name 'Thing'", ex.Message);
    }

    [Fact]
    public void An_entity_added_after_the_packages_by_a_host_that_replaced_the_customizer_is_caught_on_the_finished_model()
    {
        var model = new Microsoft.EntityFrameworkCore.ModelBuilder();
        PackageTables.AddModel(model, new ClashPackage(typeof(Fake.Thing)), excludeFromMigrations: true); // the package maps first: nothing to clash with yet
        PackageTables.ThrowIfShortNameClash(model.Model); // fine
        model.Entity<Other.Thing>(); // the host adds its own afterwards, with the same short name
        var ex = Assert.Throws<InvalidOperationException>(() => PackageTables.ThrowIfShortNameClash(model.Model));
        Assert.Contains("short name 'Thing'", ex.Message);
        Assert.Contains("rename the package's class", ex.Message);
    }

    [Fact]
    public void A_package_entity_whose_short_name_an_app_entity_already_has_is_refused_with_the_way_out()
    {
        var model = new Microsoft.EntityFrameworkCore.ModelBuilder();
        model.Entity<Order>(); // the app's own Order
        var ex = Assert.Throws<InvalidOperationException>(() => PackageTables.AddModel(model, new ClashPackage(typeof(Fake.Order)), excludeFromMigrations: true));
        Assert.Contains("short name 'Order'", ex.Message);
        Assert.Contains("rename the package's class", ex.Message);
        // A name no one has is fine, and two packages cannot share one either.
        PackageTables.AddModel(model, new ClashPackage(typeof(Fake.Thing)), excludeFromMigrations: true);
        Assert.Throws<InvalidOperationException>(() => PackageTables.AddModel(model, new ClashPackage(typeof(Other.Thing)), excludeFromMigrations: true));
    }
}
