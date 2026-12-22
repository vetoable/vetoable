using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

public sealed class Client { public int Id { get; set; } [Sensitive] public string Email { get; set; } = ""; [Sensitive] public string Name { get; set; } = ""; }
public sealed class Ticket { public int Id { get; set; } public int ClientId { get; set; } public Client? Client { get; set; } }
public sealed class Note { public int Id { get; set; } public int TicketId { get; set; } public Ticket? Ticket { get; set; } public string Text { get; set; } = ""; }

public sealed class HelpDb(DbContextOptions<HelpDb> o) : DbContext(o)
{
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<Note> Notes => Set<Note>();
}

/// <summary>ADR 0016 §11: the sensitive values two steps away (a Note's Ticket's Client) are found; three steps are not read.</summary>
public class SensitiveDepthTests
{
    [Fact]
    public async Task Two_steps_away_is_found()
    {
        await using var conn = new SqliteConnection("DataSource=:memory:");
        await conn.OpenAsync();
        var services = new ServiceCollection().AddDbContext<HelpDb>(o => o.UseSqlite(conn)).BuildServiceProvider();
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HelpDb>();
            await db.Database.EnsureCreatedAsync();
            db.Notes.Add(new Note { Id = 7, Text = "x", Ticket = new Ticket { Id = 3, Client = new Client { Id = 1, Email = "nora@example.org", Name = "Nora Quinn" } } });
            await db.SaveChangesAsync();
        }
        SemanticModel model;
        await using (var scope = services.CreateAsyncScope())
            model = SemanticModelBuilder.Build(scope.ServiceProvider.GetRequiredService<HelpDb>().Model, new ActionRegistry([]));
        var values = new EfSensitiveValues<HelpDb>(services.GetRequiredService<IServiceScopeFactory>(), model);
        var diff = new Diff([new EntityChange("Note", "7", ChangeKind.Modified, [new FieldChange("Text", "x", "y")])], []);
        var cs = new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("sam"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("notes.edit", "h", "{}"), Diff = diff, Fingerprint = "fp", RequiredApprovals = 1,
            CreatedAtUtc = DateTimeOffset.UtcNow, ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1),
        };
        var found = await values.OfAsync(cs, default);
        Assert.Contains("nora@example.org", found);
        Assert.Contains("Nora Quinn", found);
    }
}
