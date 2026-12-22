using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Agent.Tests;

public sealed class S3rNote { public int Id { get; set; } public Guid changeSetId { get; set; } public string Text { get; set; } = ""; }

public sealed class S3rNotesDb(DbContextOptions<S3rNotesDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) { b.Entity<S3rNote>().Property(x => x.Id).ValueGeneratedNever(); b.AddVetoable(); }
}

/// <summary>Sprint 3 closing recheck, A5: only action tools make a Proposed step (ADR 0008 §3).</summary>
public class S3RecheckAgentTests
{
    [Fact]
    public async Task A_read_whose_row_has_a_changeSetId_field_is_not_a_proposal()
    {
        var other = Guid.NewGuid();
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var chat = new ScriptedChat(_ => ScriptedChat.Call("get", new { entity = "S3rNote", key = "1" }), _ => ScriptedChat.Say("done"));
        var s = new ServiceCollection();
        s.AddDbContext<S3rNotesDb>(o => o.UseSqlite(conn));
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<S3rNotesDb>(v => v.AddAgentProfile("agent:notes", [], ["S3rNote"]));
        s.AddSingleton<IChatClient>(chat).AddVetoableAgent();
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<S3rNotesDb>();
            db.Database.EnsureCreated();
            db.Add(new S3rNote { Id = 1, changeSetId = other, Text = "points at someone else's change" });
            db.SaveChanges();
        }
        var request = new AgentRunRequest(Principal.Human("jordan").Via(Principal.Agent("agent:notes")), [new ChatMessage(ChatRole.User, "read note 1")]) { Limits = new AgentLimits() };
        var steps = new List<AgentStep>();
        await foreach (var step in sp.GetRequiredService<VetoableAgent>().RunAsync(request)) steps.Add(step);
        var result = steps.First(x => x.Kind == AgentStepKind.ToolResult);
        Assert.Contains(other.ToString(), result.Json); // the read really returned the field at the root
        Assert.DoesNotContain(steps, x => x.Kind == AgentStepKind.Proposed);
    }
}
