using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;

namespace Vetoable.Matrix.Tests;

public sealed class NotATask { public int Close(int id) => id; }
public sealed class AttrClose(CleanDb db)
{
    [AgentAction("tickets.close2", Undo = "tickets.close2")] public Task Close(int id, CancellationToken ct) => db.SaveChangesAsync(ct);
}
public sealed class UndoByJson(CleanDb db)
{
    [AgentAction("tickets.open")] public Task Open(int id, CancellationToken ct) => db.SaveChangesAsync(ct);
    [AgentAction("tickets.reopen")] public Task Reopen(int id, CancellationToken ct) => db.SaveChangesAsync(ct);
}

/// <summary>Sprint 4 retro: tests for the mutants that survived (J4, J10, J11, J12, D3, T5).</summary>
public class S4GapTests
{
    private static ServiceProvider App(Action<VetoableBuilder> v, string conn = "")
    {
        var keep = new SqliteConnection(conn.Length > 0 ? conn : $"Data Source=file:s4g{Guid.NewGuid():N}?mode=memory&cache=shared");
        keep.Open();
        var s = new ServiceCollection();
        s.AddSingleton(keep);
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        s.AddDbContext<CleanDb>(o => o.UseSqlite(keep.ConnectionString));
        s.AddVetoable<CleanDb>(v);
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CleanDb>();
        db.Database.EnsureCreated();
        db.Tickets.Add(new Ticket { Id = 7, Title = "Printer", Assignee = "jordan" });
        db.SaveChanges();
        return sp;
    }

    [Fact]
    public async Task J4_a_field_hidden_in_json_never_reaches_an_agent()
    {
        await using var sp = App(v => v.UseJson("""{ "entities": { "Ticket": { "fields": { "Assignee": { "hidden": true } } } } }"""));
        Assert.DoesNotContain(sp.GetRequiredService<SemanticModel>().Entity("Ticket")!.Fields, f => f.Name == "Assignee");
        var tools = new VetoableToolset(sp, sp.GetRequiredService<SemanticModel>(), new VetoableToolOptions());
        var query = tools.CreateTools(Principal.Human("jordan").Via(Principal.Agent("agent:a"))).Single(t => t.Name == "query");
        var rows = System.Text.Json.JsonSerializer.SerializeToElement(await query.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments(
            new Dictionary<string, object?> { ["entity"] = "Ticket" })));
        Assert.False(rows[0].TryGetProperty("Assignee", out _));
    }

    [Fact]
    public void J10_an_action_with_an_attribute_and_a_json_method_stops_startup() =>
        Assert.Contains("one place", Assert.ThrowsAny<Exception>(() => App(v =>
        {
            v.AddActions<UndoByJson>();
            v.UseJson("""{ "actions": { "tickets.open": { "method": "Vetoable.Matrix.Tests.UndoByJson.Reopen" } } }""");
        })).Message);

    [Fact]
    public void J11_a_json_method_that_is_not_async_stops_startup() =>
        Assert.Contains("must return Task", Assert.ThrowsAny<Exception>(() => App(v =>
            v.UseJson("""{ "actions": { "x.close": { "method": "Vetoable.Matrix.Tests.NotATask.Close" } } }"""))).Message);

    [Fact]
    public async Task J12_undo_said_in_json_is_used()
    {
        await using var sp = App(v =>
        {
            v.AddActions<UndoByJson>();
            v.UseJson("""{ "actions": { "tickets.open": { "undo": "tickets.reopen" } } }""");
        });
        Assert.Equal("tickets.reopen", sp.GetRequiredService<ActionRegistry>().UndoOf("tickets.open"));
    }

    [Fact]
    public async Task D3_with_the_default_authorizer_an_agent_alone_cannot_propose()
    {
        await using var sp = App(_ => { });
        var call = sp.GetRequiredService<ActionRegistry>().Call(BuiltInActionNames.UpdateFields, new { entity = "Ticket", key = "7", fields = new { Status = "Closed" } });
        await Assert.ThrowsAsync<VetoableForbiddenException>(() =>
            sp.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Agent("agent:a"), InitiatorKind.Agent));
        var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("jordan").Via(Principal.Agent("agent:a")), InitiatorKind.Agent);
        Assert.Equal(ChangeSetStatus.Pending, cs.Status);
    }

    [Fact]
    public async Task T5_an_in_memory_database_gets_vetoables_tables_on_its_own_connection()
    {
        // One private :memory: database lives in its one open connection: Vetoable must create its tables there.
        var keep = new SqliteConnection("Data Source=:memory:");
        keep.Open();
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        s.AddDbContext<CleanDb>(o => o.UseSqlite(keep));
        s.AddVetoable<CleanDb>();
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CleanDb>();
            db.Database.EnsureCreated();
            db.Tickets.Add(new Ticket { Id = 7, Title = "Printer" });
            db.SaveChanges();
        }
        var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call(BuiltInActionNames.UpdateFields,
            new { entity = "Ticket", key = "7", fields = new { Status = "Closed" } }), Principal.Human("jordan"), InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Pending, cs.Status);
        await keep.DisposeAsync();
    }
}
