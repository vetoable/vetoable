using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

public sealed class PasskeyData { public byte[] PublicKey { get; set; } = []; public string? Name { get; set; } public DateTimeOffset CreatedAt { get; set; } public string[] Transports { get; set; } = []; }

/// <summary>The shape of ASP.NET Core Identity's IdentityUserPasskey (schema version 3): its own key and an owned JSON column.</summary>
public sealed class Passkey { public byte[] CredentialId { get; set; } = []; public string UserId { get; set; } = ""; public string Label { get; set; } = ""; public PasskeyData Data { get; set; } = new(); }
public sealed class Note { public int Id { get; set; } public string Title { get; set; } = ""; }

public sealed class IdentityShapedDb(DbContextOptions<IdentityShapedDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Note>().Property(n => n.Id).ValueGeneratedNever();
        b.Entity<Passkey>().HasKey(p => p.CredentialId);
        b.Entity<Passkey>().OwnsOne(p => p.Data).ToJson(); // as the passkey tables of Identity and of ABP do
        b.AddVetoable();
    }
}

public sealed class IdentityShapedActions(IdentityShapedDb db)
{
    [AgentAction("notes.rename")]
    public async Task Rename(int id, string title, CancellationToken ct = default)
    {
        (await db.Set<Note>().SingleAsync(n => n.Id == id, ct)).Title = title;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("passkeys.add")]
    public async Task Add(string label, CancellationToken ct = default)
    {
        db.Add(new Passkey { CredentialId = [1, 2, 3], UserId = "u", Label = label, Data = new PasskeyData { Name = "phone", PublicKey = [9] } });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("passkeys.relabel")]
    public async Task Relabel(string label, CancellationToken ct = default)
    {
        (await db.Set<Passkey>().SingleAsync(ct)).Label = label;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("passkeys.rename_device")]
    public async Task RenameDevice(string name, CancellationToken ct = default)
    {
        (await db.Set<Passkey>().SingleAsync(ct)).Data.Name = name;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// ADR 0027 §5: a framework's own table with a shape Vetoable cannot show (an owned JSON column: every .NET 10 app with Identity
/// passkeys, ABP's Identity module) must not stop the app. It starts with the one line AddVetoable, says what it will not show,
/// shows what it can, and refuses - in the dry run, with nothing stored - an action that writes the part it cannot show.
/// </summary>
public class UnshowableShapesTests
{
    private static async Task<(ServiceProvider App, SqliteConnection Db)> Start()
    {
        var db = new SqliteConnection("DataSource=:memory:");
        await db.OpenAsync();
        var s = new ServiceCollection();
        s.AddDbContext<IdentityShapedDb>(o => o.UseSqlite(db));
        s.AddScoped<IdentityShapedActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<IdentityShapedDb>(v => v.AddActions<IdentityShapedActions>()); // no other line
        var app = s.BuildServiceProvider();
        using var scope = app.CreateScope();
        var ctx = scope.ServiceProvider.GetRequiredService<IdentityShapedDb>();
        ctx.Database.EnsureCreated();
        ctx.Add(new Note { Id = 1, Title = "old" });
        ctx.Add(new Passkey { CredentialId = [7], UserId = "u", Label = "mine", Data = new PasskeyData { Name = "laptop" } });
        ctx.SaveChanges();
        return (app, db);
    }

    private static Task<ChangeSet> Propose(ServiceProvider app, string action, object args) =>
        app.GetRequiredService<ChangeSetService>().ProposeAsync(app.GetRequiredService<ActionRegistry>().Call(action, args), Principal.Human("priya"), InitiatorKind.Human);

    [Fact]
    public async Task The_app_starts_with_one_line_and_says_what_it_will_not_show()
    {
        var (app, db) = await Start();
        await using var _ = db;
        await using var __ = app;
        var model = app.GetRequiredService<SemanticModel>();
        Assert.NotNull(model.Entity("Passkey")); // readable: its own columns
        Assert.DoesNotContain(model.Entity("Passkey")!.Fields, f => f.Name.StartsWith("Data", StringComparison.Ordinal)); // never the JSON column
        var notes = app.GetRequiredService<VetoableHealth>().Notes;
        Assert.Contains(notes, n => n.Contains("Passkey.Data (owned JSON)") && n.Contains("refused"));
    }

    [Fact]
    public async Task Other_actions_work_and_so_does_a_change_to_the_tables_own_columns()
    {
        var (app, db) = await Start();
        await using var _ = db;
        await using var __ = app;
        var renamed = await Propose(app, "notes.rename", new { id = 1, title = "new" });
        Assert.Contains(renamed.Diff.Changes, c => c.Entity == "Note" && c.Fields.Any(f => f is { Field: "Title", Before: "old", After: "new" }));
        var relabel = await Propose(app, "passkeys.relabel", new { label = "work" }); // the JSON column is untouched: everything that changes is shown
        Assert.Contains(relabel.Diff.Changes.Single().Fields, f => f is { Field: "Label", Before: "mine", After: "work" });
    }

    [Theory]
    [InlineData("passkeys.add")]
    [InlineData("passkeys.rename_device")]
    public async Task An_action_that_writes_the_part_it_cannot_show_is_refused_and_nothing_is_stored(string action)
    {
        var (app, db) = await Start();
        await using var _ = db;
        await using var __ = app;
        var args = action == "passkeys.add" ? (object)new { label = "x" } : new { name = "tablet" };
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(app, action, args));
        Assert.IsType<VetoablePeopleOnlyException>(ex); // people read why; an agent gets the generic text
        Assert.Contains("Passkey.Data (owned JSON)", ex.Message);
        using var scope = app.CreateScope();
        var ctx = scope.ServiceProvider.GetRequiredService<IdentityShapedDb>();
        Assert.Equal(1, ctx.Set<Passkey>().Count());
        Assert.Equal("laptop", ctx.Set<Passkey>().Single().Data.Name);
    }
}
