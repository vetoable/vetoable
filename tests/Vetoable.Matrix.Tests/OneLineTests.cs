using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;

namespace Vetoable.Matrix.Tests;

// ---- a client's app that knows nothing of Vetoable: no attributes, no OnModelCreating call, no authorizer ----
public sealed class Ticket
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    [DirectEdit]
    public string Status { get; set; } = "Open";
    public string Assignee { get; set; } = "";
}

public sealed class CleanDb(DbContextOptions<CleanDb> o) : DbContext(o)
{
    public DbSet<Ticket> Tickets => Set<Ticket>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Ticket>().Property(t => t.Id).ValueGeneratedNever();
}

/// <summary>Sprint 4, T9.5, T9.6, T9.9 (ADR 0011): one line in, one line out; the client's code and migrations untouched.</summary>
[Collection("db")]
public class OneLineTests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");

    private static ServiceProvider App(Action<DbContextOptionsBuilder> use, bool vetoable, string? approvers = "priya")
    {
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            approvers is null ? [] : [new KeyValuePair<string, string?>("Vetoable:Approvers", approvers)]).Build());
        s.AddDbContext<CleanDb>(o => use(o));
        if (vetoable) s.AddVetoable<CleanDb>(); // THE line
        return s.BuildServiceProvider();
    }

    private static T Q<T>(IServiceProvider sp, Func<CleanDb, T> f) { using var scope = sp.CreateScope(); return f(scope.ServiceProvider.GetRequiredService<CleanDb>()); }

    private static void Seed(IServiceProvider sp) => Q(sp, db =>
    {
        db.Database.EnsureCreated();
        db.Tickets.Add(new Ticket { Id = 7, Title = "Printer", Assignee = "jordan" });
        return db.SaveChanges();
    });

    private static async Task<System.Text.Json.JsonElement> Call(VetoableToolset tools, Principal who, string name, object args)
    {
        var tool = tools.CreateTools(who).Single(t => t.Name == name);
        var dict = System.Text.Json.JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        return System.Text.Json.JsonSerializer.SerializeToElement(await tool.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments(dict)));
    }

    private static VetoableToolset Tools(ServiceProvider sp) =>
        new(sp, sp.GetRequiredService<SemanticModel>(), new VetoableToolOptions());

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task One_line_in_an_agent_proposes_a_person_approves_it_applies(Provider p)
    {
        var use = dbs.Fresh(p);
        await using var sp = App(use, vetoable: true);
        Seed(sp);
        var tools = Tools(sp);
        var agent = Jordan.Via(Principal.Agent("agent:assistant")); // no profile declared: the default one (ADR 0011 §3)

        var rows = await Call(tools, agent, "query", new { entity = "Ticket" });
        Assert.Equal("Printer", rows[0].GetProperty("Title").GetString());
        var proposed = await Call(tools, agent, "vetoable_update_fields", new { entity = "Ticket", key = "7", fields = new { Status = "Closed" } });
        var id = proposed.GetProperty("changeSetId").GetGuid();
        Assert.Equal("Pending", proposed.GetProperty("status").GetString());
        Assert.Equal("Open", Q(sp, db => db.Tickets.Single().Status)); // nothing applied by an agent

        var vetoable = sp.GetRequiredService<ChangeSetService>();
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => vetoable.ApproveAsync(id, Jordan)); // not an approver (and the author)
        var done = await vetoable.ApproveAsync(id, Principal.Human("priya"));
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        Assert.Equal("Closed", Q(sp, db => db.Tickets.Single().Status));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_clients_migrations_never_see_vetoables_tables_and_one_line_out_leaves_the_app_working(Provider p)
    {
        var use = dbs.Fresh(p);
        await using (var sp = App(use, vetoable: true))
        {
            Seed(sp);
            Q(sp, db =>
            {
                var model = db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;
                var ops = db.GetService<IMigrationsModelDiffer>().GetDifferences(null, model.GetRelationalModel());
                var tables = ops.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.CreateTableOperation>().Select(o => o.Name).ToList();
                Assert.Equal(["Tickets"], tables); // what `dotnet ef migrations add` would write: the client's tables only
                return 0;
            });
            var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(
                sp.GetRequiredService<ActionRegistry>().Call(BuiltInActionNames.UpdateFields, new { entity = "Ticket", key = "7", fields = new { Status = "Closed" } }),
                Jordan, InitiatorKind.Human);
            Assert.Equal(ChangeSetStatus.Pending, cs.Status); // Vetoable created its own tables to store it
        }

        await using var without = App(use, vetoable: false); // the line taken out
        Q(without, db =>
        {
            Assert.Null(db.Model.FindEntityType(typeof(ChangeSetRow)));
            db.Tickets.Single().Status = "Done";
            return db.SaveChanges();
        });
        Assert.Equal("Done", Q(without, db => db.Tickets.Single().Status));
    }

    [Fact]
    public async Task Without_approvers_nothing_can_be_approved_and_startup_says_why()
    {
        await using var sp = App(dbs.Fresh(Provider.Sqlite), vetoable: true, approvers: null);
        Seed(sp);
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var cs = await vetoable.ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call(BuiltInActionNames.UpdateFields,
            new { entity = "Ticket", key = "7", fields = new { Status = "Closed" } }), Jordan, InitiatorKind.Human);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => vetoable.ApproveAsync(cs.Id, Principal.Human("priya")));
        sp.GetRequiredService<IVetoableAuthorizer>();
        Assert.Contains(sp.GetRequiredService<VetoableHealth>().Warnings, w => w.Contains("Vetoable:Approvers"));
    }

    [Fact]
    public async Task An_agent_alone_may_do_nothing_by_default()
    {
        await using var sp = App(dbs.Fresh(Provider.Sqlite), vetoable: true);
        Seed(sp);
        var result = await Call(Tools(sp), Principal.Agent("agent:assistant"), "query", new { entity = "Ticket" });
        Assert.True(result.TryGetProperty("error", out _));
        var proposed = await Call(Tools(sp), Principal.Agent("agent:assistant"), "vetoable_update_fields",
            new { entity = "Ticket", key = "7", fields = new { Status = "Closed" } });
        Assert.True(proposed.TryGetProperty("error", out _));
    }

    [Fact]
    public void A_host_that_says_AddVetoable_in_OnModelCreating_too_keeps_working()
    {
        var model = new ModelBuilder();
        model.AddVetoable();
        model.AddVetoable();
        Assert.Single(model.Model.GetEntityTypes(), t => t.ClrType == typeof(ChangeSetRow));
    }
}
