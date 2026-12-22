using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable;

namespace Examples.Tests;

/// <summary>
/// Defects of the product found while the docs were run, each as the smallest scenario that showed it. Both are fixed, and the
/// scenarios stay as tests: a new one found the same way starts here, skipped, with the defect in its Skip text.
/// </summary>
public class KnownDefects
{
    public sealed class Visit { public int Id { get; set; } public DateTime At { get; set; } }

    public sealed class VisitContext(DbContextOptions<VisitContext> options) : DbContext(options)
    {
        public DbSet<Visit> Visits => Set<Visit>();
    }

    public sealed class Visits(VisitContext db)
    {
        [AgentAction("visits.add", Label = "Visit")]
        public async Task Add(CancellationToken ct = default)
        {
            db.Visits.Add(new Visit { At = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc) }); // the same value in every run
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// A DateTime whose Kind is Utc or Local (DateTime.UtcNow, DateTime.Now, a parsed "...Z") written to an ordinary DateTime column.
    /// SQLite gives the value back with Kind Unspecified, and the check after SaveChanges compared the text with the kind in it
    /// ("2026-01-02T03:04:05.0000000Z" against "2026-01-02T03:04:05.0000000"), so the suggestion was refused with 422 "does not
    /// fit its column". Now the suggestion is made and shows the time as the database keeps it.
    /// </summary>
    [Fact]
    public async Task A_utc_DateTime_written_to_an_ordinary_column_is_a_suggestion_like_any_other()
    {
        await using var app = await PageApp<VisitContext>.StartAsync(null, v => v.AddActions<Visits>(), services: s => s.AddScoped<Visits>());
        var (status, card) = await app.SuggestAsync("priya", "visits.add", new { });
        Assert.True(status == 201, card.ToString());
        Assert.Contains("2026-01-02T03:04:05.0000000", card.ToString());
        Assert.DoesNotContain("2026-01-02T03:04:05.0000000Z", card.ToString()); // as the column keeps it: no kind
    }

    public sealed class Invoice { public int Id { get; set; } public decimal Amount { get; set; } }

    public sealed class InvoiceContext(DbContextOptions<InvoiceContext> options) : DbContext(options)
    {
        public DbSet<Invoice> Invoices => Set<Invoice>();
    }

    public sealed class Invoices(InvoiceContext db)
    {
        [AgentAction("invoices.change", Label = "Change an invoice")]
        public async Task Change(int id, decimal amount, CancellationToken ct = default)
        {
            (await db.Invoices.SingleAsync(i => i.Id == id, ct)).Amount = amount;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// What "readOnly" promises (ADR 0033). The XML doc of [AgentReadOnly] said an agent may "never propose changes" to the entity, but
    /// only a direct edit (vetoable.update_fields) was refused: an agent's suggestion through an action of the app that writes it
    /// was made, and applied when a person approved. Now it is refused when it is made, and the person's own suggestion is not.
    /// </summary>
    [Fact]
    public async Task An_agents_suggestion_that_changes_a_read_only_entity_is_refused()
    {
        await using var app = await PageApp<InvoiceContext>.StartAsync("""{ "entities": { "Invoice": { "readOnly": true } } }""",
            v => v.AddActions<Invoices>(), db => db.Invoices.Add(new Invoice { Amount = 100 }), services: s => s.AddScoped<Invoices>());
        using var scope = app.Services.CreateScope();
        var call = scope.ServiceProvider.GetRequiredService<ActionRegistry>().Call("invoices.change", new { id = 1, amount = 1 });
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => scope.ServiceProvider.GetRequiredService<ChangeSetService>()
            .ProposeAsync(call, Principal.Human("priya").Via(Principal.Agent("agent:assistant")), InitiatorKind.Agent));
        var (status, card) = await app.SuggestAsync("priya", "invoices.change", new { id = 1, amount = 1 }); // the person herself, over the API
        Assert.True(status == 201, card.ToString());
    }
}
