using Vetoable.EntityFrameworkCore.Tests;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;

namespace Vetoable.Matrix.Tests;

// Sprint 4 retro break tests. A red Holds_ is a hole; Probe_ only measures (prints what happened).

/// <summary>A clean app that also keeps the built-in agent's conversations in its own database (AddVetoableAgentStore).</summary>
public sealed class S4ChatDb(DbContextOptions<S4ChatDb> o) : DbContext(o)
{
    public DbSet<Ticket> Tickets => Set<Ticket>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Ticket>().Property(t => t.Id).ValueGeneratedNever();
        b.AddVetoableAgent(); // the documented way to persist conversations
    }
}

/// <summary>A host's own model customizer: here it adds a query filter, as multi-tenant apps do.</summary>
public sealed class S4HostCustomizer(ModelCustomizerDependencies d) : RelationalModelCustomizer(d)
{
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);
        modelBuilder.Entity<Ticket>().HasQueryFilter(t => t.Assignee != "other-tenant");
    }
}

/// <summary>A host authorizer that lets every signed-in principal do everything but approve (a common first version).</summary>
public sealed class S4OpenAuthorizer : IVetoableAuthorizer
{
    public Task<bool> CanProposeAsync(Principal principal, ActionCall action, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanApproveAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) => Task.FromResult(approver.Id == "priya");
    public Task<bool> CanReadAsync(Principal principal, string entity, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanUseActionAsync(Principal principal, string actionName, CancellationToken ct) => Task.FromResult(true);
}

[Collection("db")]
public class S4BreakTests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Agent = Principal.Agent("agent:assistant");

    private static ServiceProvider App<TDb>(Action<DbContextOptionsBuilder> use, Action<IServiceCollection>? before = null,
        Action<IServiceCollection>? after = null, Action<VetoableBuilder>? configure = null, bool dbFirst = true) where TDb : DbContext
    {
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        before?.Invoke(s);
        if (dbFirst) s.AddDbContext<TDb>(o => use(o));
        s.AddVetoable<TDb>(configure);
        if (!dbFirst) s.AddDbContext<TDb>(o => use(o));
        after?.Invoke(s);
        return s.BuildServiceProvider();
    }

    private static T Q<T, TDb>(IServiceProvider sp, Func<TDb, T> f) where TDb : DbContext
    { using var scope = sp.CreateScope(); return f(scope.ServiceProvider.GetRequiredService<TDb>()); }

    private static void Seed(IServiceProvider sp) => Q<int, CleanDb>(sp, db =>
    {
        db.Database.EnsureCreated();
        db.Tickets.Add(new Ticket { Id = 7, Title = "Printer", Assignee = "jordan" });
        return db.SaveChanges();
    });

    private static ActionCall Close(IServiceProvider sp, int id = 7) => sp.GetRequiredService<ActionRegistry>().Call(BuiltInActionNames.UpdateFields,
        new { entity = "Ticket", key = id.ToString(), fields = new { Status = "Closed" } });

    // ---------------------------------------------------------------- 1. one line: defaults

    /// <summary>
    /// ADR 0011 §3 / AgentProfile docs: "an agent without a profile may do nothing", "an agent alone: nothing". The default profile
    /// is installed whenever no profile is declared - also when the host brings its own authorizer. Then any agent id, alone,
    /// gets every action but undo (update_fields and every vetoable.json method included), on every entity.
    /// </summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Holds_without_profiles_an_agent_alone_gets_nothing_even_with_the_hosts_own_authorizer(bool registeredBefore)
    {
        await using var sp = App<CleanDb>(dbs.Fresh(Provider.Sqlite),
            before: registeredBefore ? s => s.AddSingleton<IVetoableAuthorizer, S4OpenAuthorizer>() : null,
            after: registeredBefore ? null : s => s.AddSingleton<IVetoableAuthorizer, S4OpenAuthorizer>());
        Seed(sp);
        var gate = sp.GetRequiredService<ChangeSetService>().Permissions;
        Assert.IsType<S4OpenAuthorizer>(sp.GetRequiredService<IVetoableAuthorizer>()); // the host's authorizer is the one used
        Assert.False(await gate.CanProposeAsync(Principal.Agent("agent:anything"), Close(sp), default),
            "an agent with no declared profile, acting alone, may propose update_fields");
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Holds_a_host_authorizer_registered_before_or_after_the_line_replaces_the_default(bool registeredBefore)
    {
        await using var sp = App<CleanDb>(dbs.Fresh(Provider.Sqlite),
            before: registeredBefore ? s => s.AddSingleton<IVetoableAuthorizer, S4OpenAuthorizer>() : null,
            after: registeredBefore ? null : s => s.AddSingleton<IVetoableAuthorizer, S4OpenAuthorizer>());
        Seed(sp);
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var cs = await vetoable.ProposeAsync(Close(sp), Jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await vetoable.ApproveAsync(cs.Id, Principal.Human("priya"))).Status);
        Assert.Empty(sp.GetRequiredService<VetoableHealth>().Warnings); // no "no approvers" warning from a default never used
    }

    [Fact]
    public async Task Holds_an_agent_never_approves_for_an_approver_and_never_reverts_with_the_default_profile()
    {
        await using var sp = App<CleanDb>(dbs.Fresh(Provider.Sqlite));
        Seed(sp);
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var cs = await vetoable.ProposeAsync(Close(sp), Jordan, InitiatorKind.Human);
        await Assert.ThrowsAnyAsync<VetoableException>(() => vetoable.ApproveAsync(cs.Id, Principal.Human("priya").Via(Agent)));
        var done = await vetoable.ApproveAsync(cs.Id, Principal.Human("priya"));
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        Assert.False(sp.GetRequiredService<AgentProfiles>().Find("agent:x")!.AllowsAction(RevertAction.Name));
        await Assert.ThrowsAnyAsync<VetoableException>(() => vetoable.ProposeRevertAsync(cs.Id, Principal.Human("priya").Via(Agent)));
    }

    /// <summary>
    /// The built-in agent's conversations (AgentConversationRow, AgentChangeSetLink) live in the app's model when the host persists
    /// them. They are not Vetoable entities to the semantic model, so with the default authorizer and profile an agent acting for
    /// Jordan reads every person's conversation.
    /// </summary>
    [Fact]
    public async Task Holds_the_agents_conversations_are_not_an_entity_an_agent_can_read()
    {
        var use = dbs.Fresh(Provider.Sqlite);
        await using var sp = App<S4ChatDb>(use, after: s => s.AddVetoableAgentStore<S4ChatDb>());
        Q<int, S4ChatDb>(sp, db =>
        {
            db.Database.EnsureCreated();
            db.Tickets.Add(new Ticket { Id = 7, Title = "Printer" });
            db.Set<AgentConversationRow>().Add(new AgentConversationRow { Id = "chat:priya", Version = 1, Json = "{\"text\":\"priya's salary talk\"}" });
            return db.SaveChanges();
        });
        var model = sp.GetRequiredService<SemanticModel>();
        var tools = new VetoableToolset(sp, model, new VetoableToolOptions { AgentId = "agent:assistant" });
        var query = tools.CreateTools(Jordan.Via(Agent)).Single(t => t.Name == "query");
        var result = System.Text.Json.JsonSerializer.Serialize(await query.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments(
            new Dictionary<string, object?> { ["entity"] = System.Text.Json.JsonSerializer.SerializeToElement("AgentConversationRow") })));
        Assert.DoesNotContain("salary", result);
        Assert.Null(model.Entity("AgentConversationRow"));
        Assert.Null(model.Entity("AgentChangeSetLink"));
    }

    // ---------------------------------------------------------------- 2. one line: tables

    /// <summary>Integration tests recreate the database between tests (EnsureDeleted/EnsureCreated): Vetoable's tables must come back.</summary>
    [Fact(Skip = "Written limit, ADR 0011: tables are created once per database and process; recreate on a missing table is v0.2.")]
    public async Task Holds_vetoables_tables_come_back_after_the_app_recreates_its_database()
    {
        await using var sp = App<CleanDb>(dbs.Fresh(Provider.Sqlite));
        Seed(sp);
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        await vetoable.ProposeAsync(Close(sp), Jordan, InitiatorKind.Human);
        Q<int, CleanDb>(sp, db => { db.Database.ForCleanup().EnsureDeleted(); return 0; });
        Seed(sp);
        var again = await vetoable.ProposeAsync(Close(sp), Jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Pending, again.Status);
    }

    /// <summary>Two in-memory SQLite databases in one process (each test of a suite) have the same connection string.</summary>
    [Fact]
    public async Task Holds_two_in_memory_sqlite_databases_both_get_vetoables_tables()
    {
        for (var i = 0; i < 2; i++)
        {
            await using var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();
            await using var sp = App<CleanDb>(o => o.UseSqlite(connection));
            Seed(sp);
            var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(Close(sp), Jordan, InitiatorKind.Human);
            Assert.Equal(ChangeSetStatus.Pending, cs.Status);
        }
    }

    /// <summary>
    /// An empty database (provisioned by a DBA, or a fresh SQLite file) and an app that creates its schema with EnsureCreated:
    /// if Vetoable touches the database first, its tables make EnsureCreated think the schema is there, and the app's own
    /// tables are never created.
    /// </summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_vetoables_tables_first_do_not_stop_the_apps_EnsureCreated(Provider p)
    {
        await using var sp = App<CleanDb>(dbs.Fresh(p));
        Q<int, CleanDb>(sp, db => { var c = db.GetService<IRelationalDatabaseCreator>(); if (!c.Exists()) c.Create(); return 0; });
        try { await sp.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 10, default); } // e.g. a background loop at start
        catch (InvalidOperationException ex) { Assert.Contains("schema", ex.Message); } // refusing with a reason is fine
        Seed(sp); // EnsureCreated + insert a ticket
        Assert.Equal(1, Q<int, CleanDb>(sp, db => db.Tickets.Count()));
        Assert.Equal(ChangeSetStatus.Pending, (await sp.GetRequiredService<ChangeSetService>().ProposeAsync(Close(sp), Jordan, InitiatorKind.Human)).Status);
    }

    /// <summary>ADR 0011 written limit: "A host that replaced EF's IModelCustomizer itself must call modelBuilder.AddVetoable() (startup says so)".</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Holds_a_hosts_own_model_customizer_is_kept_or_startup_says_what_to_do(bool lineBeforeAddDbContext)
    {
        var use = dbs.Fresh(Provider.Sqlite);
        await using var sp = App<CleanDb>(o => { use(o); o.ReplaceService<IModelCustomizer, S4HostCustomizer>(); }, dbFirst: !lineBeforeAddDbContext);
        Exception? startup = null;
        try { sp.GetRequiredService<SemanticModel>(); } catch (Exception ex) { startup = ex; }
        if (startup is not null) { Assert.Contains("AddVetoable", startup.Message); return; }

        Q<int, CleanDb>(sp, db =>
        {
            db.Database.EnsureCreated();
            db.Tickets.Add(new Ticket { Id = 7, Title = "Ours", Assignee = "jordan" });
            db.Tickets.Add(new Ticket { Id = 8, Title = "Theirs", Assignee = "other-tenant" });
            return db.SaveChanges();
        });
        Assert.Equal(1, Q<int, CleanDb>(sp, db => db.Tickets.Count())); // the host's filter still applies
        var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(Close(sp), Jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Pending, cs.Status); // and Vetoable works
    }

    // ---------------------------------------------------------------- 3. vetoable.json "method"

    /// <summary>
    /// "method" may name any public instance method returning Task of any loaded type - Vetoable's own included. It runs at
    /// every proposal (dry run). ChangeSetService.ApproveAsync named in vetoable.json lets an agent approve as anyone.
    /// </summary>
    [Fact]
    public void Holds_vetoable_json_cannot_name_a_method_of_vetoable_or_the_framework()
    {
        foreach (var path in new[] { "Vetoable.ChangeSetService.ApproveAsync", "Vetoable.ChangeSetService.ExpireAsync", "Vetoable.ChangeSetService.WithdrawAsync" })
        {
            var json = $$"""{ "actions": { "x": { "method": "{{path}}" } } }""";
            var s = new ServiceCollection();
            s.AddDbContext<CleanDb>(o => o.UseSqlite("Data Source=:memory:"));
            var ex = Record.Exception(() => s.AddVetoable<CleanDb>(v => v.UseJson(json)));
            Assert.True(ex is not null, $"{path}: accepted at startup as an agent action");
        }
    }

    [Fact]
    public void Holds_a_vetoable_json_method_cannot_name_vetoables_own_code()
    {
        // S4-7: an action may only be a method of the app; Vetoable's ApproveAsync as an "action" would let an agent approve.
        var ex = Assert.ThrowsAny<Exception>(() => App<CleanDb>(dbs.Fresh(Provider.Sqlite),
            configure: v => v.UseJson("""{ "actions": { "tickets.helper": { "method": "Vetoable.ChangeSetService.ApproveAsync" } } }""")).GetRequiredService<SemanticModel>());
        Assert.Contains("not a method of the app", ex.Message);
    }

    // ---------------------------------------------------------------- 4. CoarserTime

    private static bool Coarser(object stored, string shown) => (bool)typeof(VetoableBuilder).Assembly
        .GetType("Vetoable.EntityFrameworkCore.DiffCapture")!.GetMethod("CoarserTime", BindingFlags.NonPublic | BindingFlags.Static)!
        .Invoke(null, [stored, shown])!;

    [Fact]
    public void Holds_coarser_time_accepts_only_the_shown_time_kept_less_precisely()
    {
        // kept: truncation and rounding to µs / ms / s, at a second boundary, negative spans
        Assert.True(Coarser(new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc).AddTicks(1234560), "2026-01-01T10:00:00.1234567Z"));
        Assert.True(Coarser(new DateTime(2026, 1, 1, 10, 0, 1, DateTimeKind.Utc), "2026-01-01T10:00:00.9999999Z"));
        Assert.True(Coarser(TimeSpan.FromTicks(-1234560), "-00:00:00.1234567"));
        // refused: another kind, another offset, the same precision
        Assert.False(Coarser(new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc).AddTicks(1234560), "2026-01-01T10:00:00.1234567"));
        Assert.False(Coarser(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero).AddTicks(1234560), "2026-01-01T12:00:00.1234567+02:00"));
        Assert.False(Coarser(new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc).AddTicks(4000000), "2026-01-01T10:00:00.5000000Z"));
        // not a coarser copy of what was shown, yet less than a second away and with fewer digits
        Assert.False(Coarser(new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc).AddTicks(9000000), "2026-01-01T10:00:00.1234567Z"),
            "10:00:00.9 accepted as a coarser 10:00:00.1234567");
    }
}
