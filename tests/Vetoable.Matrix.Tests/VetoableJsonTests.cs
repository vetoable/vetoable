using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;

namespace Vetoable.Matrix.Tests
{
    /// <summary>The client's own service, without any Vetoable attribute.</summary>
    public sealed class PlainTicketService(CleanDb db)
    {
        public async Task Close(int id, string note, CancellationToken ct)
        {
            var t = await db.Tickets.SingleAsync(x => x.Id == id, ct);
            t.Status = "Closed: " + note;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Sprint 4, T9.7 (ADR 0011 §4): vetoable.json says what attributes say, and the two never disagree silently.</summary>
    [Collection("db")]
    public class VetoableJsonTests(Databases dbs)
    {
        private const string Json = """
        {
          // comments are allowed
          "entities": {
            "Ticket": {
              "description": "A support ticket",
              "fields": {
                "Assignee": { "sensitive": true, "description": "Who works on it" },
                "Title": { "readOnly": true }
              }
            }
          },
          "actions": {
            "tickets.close": { "method": "Vetoable.Matrix.Tests.PlainTicketService.Close", "description": "Close a ticket", "requiresApproval": 2 }
          },
          "agents": { "agent:helpdesk": { "actions": ["tickets.close"], "entities": ["Ticket"] } }
        }
        """;

        private ServiceProvider App<TDb>(string? json, Action<VetoableBuilder>? more = null) where TDb : DbContext
        {
            var use = dbs.Fresh(Provider.Sqlite);
            var s = new ServiceCollection();
            s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya,marcus")]).Build());
            s.AddDbContext<TDb>(o => use(o));
            s.AddVetoable<TDb>(v => { if (json is not null) v.UseJson(json); more?.Invoke(v); });
            var sp = s.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TDb>();
            db.Database.EnsureCreated();
            if (db is CleanDb c) { c.Tickets.Add(new Ticket { Id = 7, Title = "Printer", Assignee = "jordan" }); c.SaveChanges(); }
            if (db is Attr.AttrDb a) { a.Tickets.Add(new Attr.Ticket { Id = 7, Title = "Printer", Assignee = "jordan" }); a.SaveChanges(); }
            return sp;
        }

        private static string Describe(SemanticModel m) => string.Join("\n",
            m.Entities.Select(e => $"{e.Name}|{e.Description}|{e.ReadOnly}|" + string.Join(";", e.Fields.Select(f => $"{f.Name}:{f.Description}:{f.ReadOnly}:{f.Sensitive}"))))
            + "\n" + string.Join("\n", m.Actions.Select(a => $"{a.Name}|{a.Description}|{a.RequiredApprovals}|{string.Join(",", a.Parameters.Select(p => p.Name))}"));

        [Fact]
        public async Task Json_and_attributes_give_the_same_semantic_model()
        {
            await using var fromJson = App<CleanDb>(Json);
            await using var fromAttributes = App<Attr.AttrDb>(null, v => v.AddActions<Attr.TicketService>());
            var a = Describe(fromJson.GetRequiredService<SemanticModel>());
            var b = Describe(fromAttributes.GetRequiredService<SemanticModel>());
            Assert.Equal(b, a);
            Assert.Contains("Assignee:Who works on it:False:True", a);
        }

        [Fact]
        public async Task An_action_said_only_in_json_runs_with_its_approvals_and_the_agent_profile_from_json()
        {
            await using var sp = App<CleanDb>(Json);
            var tools = new VetoableToolset(sp, sp.GetRequiredService<SemanticModel>(), new VetoableToolOptions());
            var jordan = Principal.Human("jordan").Via(Principal.Agent("agent:helpdesk"));
            var names = tools.CreateTools(jordan).Select(t => t.Name).ToList();
            Assert.Contains("tickets_close", names);
            Assert.DoesNotContain("vetoable_update_fields", names); // the profile from vetoable.json limits the agent
            var tool = tools.CreateTools(jordan).Single(t => t.Name == "tickets_close");
            var result = System.Text.Json.JsonSerializer.SerializeToElement(await tool.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments(
                new Dictionary<string, object?> { ["id"] = 7, ["note"] = "fixed" })));
            var id = result.GetProperty("changeSetId").GetGuid();
            Assert.Equal(2, result.GetProperty("requiredApprovals").GetInt32());
            var vetoable = sp.GetRequiredService<ChangeSetService>();
            await vetoable.ApproveAsync(id, Principal.Human("priya"));
            Assert.Equal(ChangeSetStatus.Applied, (await vetoable.ApproveAsync(id, Principal.Human("marcus"))).Status);
            using var scope = sp.CreateScope();
            Assert.Equal("Closed: fixed", scope.ServiceProvider.GetRequiredService<CleanDb>().Tickets.Single().Status);
        }

        [Fact]
        public void A_fact_said_differently_in_both_places_stops_startup_with_both_values()
        {
            const string disagree = """{ "entities": { "Ticket": { "fields": { "Assignee": { "sensitive": false } } } } }""";
            var ex = Assert.Throws<InvalidOperationException>(() => App<Attr.AttrDb>(disagree).GetRequiredService<SemanticModel>());
            Assert.Contains("Ticket.Assignee", ex.Message);
            Assert.Contains("True", ex.Message);
            Assert.Contains("False", ex.Message);
        }

        [Theory]
        [InlineData("""{ "entities": { "Tiket": {} } }""", "Tiket")]
        [InlineData("""{ "entities": { "Ticket": { "fields": { "Asignee": { "sensitive": true } } } } }""", "Asignee")]
        [InlineData("""{ "actions": { "tickets.reopen": { "description": "x" } } }""", "tickets.reopen")]
        [InlineData("""{ "actions": { "tickets.close": { "method": "Nope.Service.Close" } } }""", "Nope.Service")]
        public void A_typo_is_an_error_not_an_ignored_rule(string json, string named)
        {
            var ex = Assert.ThrowsAny<Exception>(() => App<CleanDb>(json).GetRequiredService<SemanticModel>());
            Assert.Contains(named, ex.Message);
        }

        [Fact]
        public void An_unknown_setting_is_an_error()
        {
            Assert.ThrowsAny<System.Text.Json.JsonException>(() => VetoableJson.Parse("""{ "entities": { "Ticket": { "sensitiv": true } } }"""));
        }
    }
}

namespace Vetoable.Matrix.Tests.Attr
{
    /// <summary>The same app, said with attributes: the semantic model must be the same.</summary>
    [Describe("A support ticket")]
    public sealed class Ticket
    {
        public int Id { get; set; }
        [AgentReadOnly] public string Title { get; set; } = "";
        [DirectEdit] public string Status { get; set; } = "Open"; // as the one-line Ticket
        [Sensitive, Describe("Who works on it")] public string Assignee { get; set; } = "";
    }

    public sealed class AttrDb(DbContextOptions<AttrDb> o) : DbContext(o)
    {
        public DbSet<Ticket> Tickets => Set<Ticket>();
        protected override void OnModelCreating(ModelBuilder b) => b.Entity<Ticket>().Property(t => t.Id).ValueGeneratedNever();
    }

    public sealed class TicketService(AttrDb db)
    {
        [AgentAction("tickets.close", Description = "Close a ticket"), RequiresApproval(2)]
        public async Task Close(int id, string note, CancellationToken ct)
        {
            var t = await db.Tickets.SingleAsync(x => x.Id == id, ct);
            t.Status = "Closed: " + note;
            await db.SaveChangesAsync(ct);
        }
    }
}
