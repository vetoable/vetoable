using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Vetoable;
using Vetoable.EntityFrameworkCore;

namespace Examples.Tests;

/// <summary>
/// docs/limits.md, "Interceptors and entities that stamp time or user". The page's code is the code of this file, its piece of
/// vetoable.json is taken from the page, and each sentence the tests quote is run against an app whose DbContext has an
/// interceptor that stamps every save, as Identity, ABP and many apps do.
/// </summary>
public class StampedFieldsPageTests
{
    private const string Page = "docs/limits.md";

    /// <summary>What every variant of the ticket has: the app's interceptor writes the last three on every save.</summary>
    public interface IStampedTicket
    {
        string Title { get; set; }
        DateTimeOffset? LastModified { get; set; }
        string? LastModifiedBy { get; set; }
        string ConcurrencyStamp { get; set; }
    }

    public static class Declared
    {
        public sealed class Ticket : IStampedTicket
        {
            public int Id { get; set; }
            public string Title { get; set; } = "";
            // snippet: stamped
            [Stamped(StampKind.Time)] public DateTimeOffset? LastModified { get; set; }
            [Stamped(StampKind.Person)] public string? LastModifiedBy { get; set; }
            [Stamped(StampKind.Token)] [ConcurrencyCheck] public string ConcurrencyStamp { get; set; } = "";
            // end snippet
        }

        public sealed class Context(DbContextOptions<Context> options) : DbContext(options)
        {
            public DbSet<Ticket> Tickets => Set<Ticket>();
        }

        public sealed class Tickets(Context db)
        {
            [AgentAction("tickets.rename", Label = "Rename")]
            public async Task Rename(int id, string title, CancellationToken ct = default)
            {
                (await db.Tickets.SingleAsync(t => t.Id == id, ct)).Title = title;
                await db.SaveChangesAsync(ct);
            }
        }
    }

    /// <summary>The same ticket with no attribute: what it stamps is said in vetoable.json, or not at all.</summary>
    public static class Plain
    {
        public sealed class Ticket : IStampedTicket
        {
            public int Id { get; set; }
            public string Title { get; set; } = "";
            public DateTimeOffset? LastModified { get; set; }
            public string? LastModifiedBy { get; set; }
            [ConcurrencyCheck] public string ConcurrencyStamp { get; set; } = "";
        }

        public sealed class Context(DbContextOptions<Context> options) : DbContext(options)
        {
            public DbSet<Ticket> Tickets => Set<Ticket>();
        }

        public sealed class Tickets(Context db)
        {
            [AgentAction("tickets.rename", Label = "Rename")]
            public async Task Rename(int id, string title, CancellationToken ct = default)
            {
                (await db.Tickets.SingleAsync(t => t.Id == id, ct)).Title = title;
                await db.SaveChangesAsync(ct);
            }
        }
    }

    /// <summary>The app's own interceptor, as apps have it: every saved ticket gets the time, the signed-in person and a new token.</summary>
    public sealed class StampInterceptor(IHttpContextAccessor http) : SaveChangesInterceptor
    {
        /// <summary>For the test of a time that is not the clock's: the stamp is this far from now.</summary>
        public static TimeSpan Skew;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            foreach (var entry in eventData.Context!.ChangeTracker.Entries<IStampedTicket>().Where(e => e.State is EntityState.Added or EntityState.Modified))
            {
                entry.Entity.LastModified = DateTimeOffset.UtcNow + Skew;
                entry.Entity.LastModifiedBy = http.HttpContext?.User.FindFirst("sub")?.Value;
                entry.Entity.ConcurrencyStamp = Guid.NewGuid().ToString();
            }
            return base.SavingChangesAsync(eventData, result, ct);
        }
    }

    private static Task<PageApp<Declared.Context>> DeclaredApp() => PageApp<Declared.Context>.StartAsync(null, v => v.AddActions<Declared.Tickets>(),
        db => db.Tickets.Add(new Declared.Ticket { Title = "Printer is offline" }),
        services: s => s.AddScoped<Declared.Tickets>().AddScoped<StampInterceptor>(), database: (sp, o) => o.AddInterceptors(sp.GetRequiredService<StampInterceptor>()));

    private static Task<PageApp<Plain.Context>> PlainApp(string? json) => PageApp<Plain.Context>.StartAsync(json, v => v.AddActions<Plain.Tickets>(),
        db => db.Tickets.Add(new Plain.Ticket { Title = "Printer is offline" }),
        services: s => s.AddScoped<Plain.Tickets>().AddScoped<StampInterceptor>(), database: (sp, o) => o.AddInterceptors(sp.GetRequiredService<StampInterceptor>()));

    private static void ReadsSetWhenApplied(JsonElement card)
    {
        foreach (var field in new[] { "LastModified", "LastModifiedBy", "ConcurrencyStamp" })
            Assert.Equal("(set when applied)", PageApp<DbContext>.Field(card, "Ticket", field).After);
        Assert.Equal(("Printer is offline", "Printer on floor 2 is offline"), PageApp<DbContext>.Field(card, "Ticket", "Title"));
    }

    /// <summary>"Declare those fields stamped and the change is not Stale because of them", with the attributes of the page.</summary>
    [Fact]
    public async Task With_the_attributes_the_stamps_read_set_when_applied_and_the_apply_writes_its_own()
    {
        await using var app = await DeclaredApp();
        var (status, card) = await app.SuggestAsync("priya", "tickets.rename", new { id = 1, title = "Printer on floor 2 is offline" });
        Assert.Equal(201, status);
        ReadsSetWhenApplied(card); // "Approvers see (set when applied) instead of a value"

        // The dry run stamped priya and its own time and token; the apply stamps marcus, a later time and another token, and is not out of date.
        var (_, applied) = await app.ApproveAsync("marcus", card);
        Assert.Equal("Applied", applied.GetProperty("status").GetString());
        var ticket = app.Read(db => db.Tickets.Single());
        Assert.Equal(("Printer on floor 2 is offline", "marcus"), (ticket.Title, ticket.LastModifiedBy)); // "a stamped person is the author, an approver or the one who applied it"
        Assert.Equal(ticket.LastModifiedBy, PageApp<DbContext>.Field(applied, "Ticket", "LastModifiedBy").After); // "shown in the applied diff"

        // "At startup Vetoable names the interceptors it sees"
        Assert.Contains(app.Services.GetRequiredService<VetoableHealth>().Advice, a => a.StartsWith("Context has SaveChanges interceptors: StampInterceptor.") && a.Contains("Declare those fields stamped"));
    }

    /// <summary>"or in vetoable.json": the piece of the page, on a ticket that has no attribute.</summary>
    [Fact]
    public async Task With_the_pages_piece_of_vetoable_json_the_same_holds_without_any_attribute()
    {
        await using var app = await PlainApp(DocJson.File(Page, "stamped-fields"));
        var (status, card) = await app.SuggestAsync("priya", "tickets.rename", new { id = 1, title = "Printer on floor 2 is offline" });
        Assert.Equal(201, status);
        ReadsSetWhenApplied(card);
        var (_, applied) = await app.ApproveAsync("marcus", card);
        Assert.Equal("Applied", applied.GetProperty("status").GetString());
        Assert.Equal("marcus", app.Read(db => db.Tickets.Single().LastModifiedBy));
    }

    /// <summary>"A name is never stamped by itself: only a declaration makes it so": the same app without one cannot apply the change.</summary>
    [Fact]
    public async Task Without_a_declaration_the_stamps_make_the_change_out_of_date()
    {
        await using var app = await PlainApp(null);
        var (status, card) = await app.SuggestAsync("priya", "tickets.rename", new { id = 1, title = "Printer on floor 2 is offline" });
        Assert.Equal(201, status);
        Assert.NotEqual("(set when applied)", PageApp<DbContext>.Field(card, "Ticket", "LastModifiedBy").After);
        var (_, applied) = await app.ApproveAsync("marcus", card);
        Assert.Equal("Stale", applied.GetProperty("status").GetString());
        Assert.Equal("Printer is offline", app.Read(db => db.Tickets.Single().Title));
    }

    /// <summary>"Vetoable still checks, in every run, that a stamped time is near the clock": a stamp that is not a time of now is refused.</summary>
    [Fact]
    public async Task A_stamped_time_far_from_the_clock_is_refused()
    {
        await using var app = await DeclaredApp();
        StampInterceptor.Skew = TimeSpan.FromDays(30); // "A time the app computes from something else (a due date) ... fails the check"
        try
        {
            var (status, problem) = await app.SuggestAsync("priya", "tickets.rename", new { id = 1, title = "Printer on floor 2 is offline" });
            Assert.True(status is 422 or 403, $"{status} {problem}");
            Assert.Contains("LastModified", problem.GetProperty("detail").GetString());
        }
        finally { StampInterceptor.Skew = default; }
    }

    /// <summary>"A key, a foreign key, a money field and a direct edit cannot be", and "A token is accepted only for a property EF Core knows as a concurrency token".</summary>
    [Fact]
    public async Task Startup_refuses_a_stamp_on_what_cannot_be_one()
    {
        var piece = DocJson.File(Page, "stamped-fields");
        async Task<string> Refused(string from, string to)
        {
            Assert.Contains(from, piece);
            return (await Assert.ThrowsAnyAsync<Exception>(async () => { await using var app = await PlainApp(piece.Replace(from, to)); })).Message;
        }
        Assert.Contains("Ticket.Id", await Refused("\"LastModified\": { \"stamped\": \"time\" }", "\"LastModified\": { \"stamped\": \"time\" }, \"Id\": { \"stamped\": \"time\" }"));
        Assert.Contains("Ticket.Title", await Refused("\"LastModified\": { \"stamped\": \"time\" }", "\"LastModified\": { \"stamped\": \"time\" }, \"Title\": { \"stamped\": \"token\" }"));
        Assert.Contains("Ticket.Title", await Refused("\"LastModified\": { \"stamped\": \"time\" }", "\"LastModified\": { \"stamped\": \"time\" }, \"Title\": { \"stamped\": \"person\", \"directEdit\": true }"));
    }

    // ---- "Take such values from the app's own rules, or from IVetoableValues"

    public sealed class Loan { public int Id { get; set; } public string Item { get; set; } = ""; public DateTimeOffset DueAt { get; set; } public string? RequestedBy { get; set; } }

    public sealed class LoanContext(DbContextOptions<LoanContext> options) : DbContext(options)
    {
        public DbSet<Loan> Loans => Set<Loan>();
    }

    public sealed class Loans(LoanContext db, IVetoableValues values, VetoableExecutionContext run)
    {
        [AgentAction("loans.lend", Label = "Lend")]
        public async Task Lend(string item, CancellationToken ct = default)
        {
            // snippet: values
            var now = values.UtcNow();       // recorded in the dry run, replayed at apply; real time outside a run
            var person = run.ActingAs?.Subject.Id;  // VetoableExecutionContext: the author, never the approver; null outside a run
            // end snippet
            db.Loans.Add(new Loan { Item = item, DueAt = now.AddDays(14), RequestedBy = person });
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>The two lines of the page: a time and a person that are the same in the dry run and at apply, in ordinary fields people read and approve.</summary>
    [Fact]
    public async Task A_time_from_IVetoableValues_and_the_person_from_the_context_are_the_same_in_both_runs()
    {
        await using var app = await PageApp<LoanContext>.StartAsync(null, v => v.AddActions<Loans>(), services: s => s.AddScoped<Loans>());
        var before = DateTimeOffset.UtcNow;
        var (status, card) = await app.SuggestAsync("priya", "loans.lend", new { item = "Projector" });
        Assert.Equal(201, status);
        var shown = PageApp<LoanContext>.Field(card, "Loan", "DueAt").After!;
        Assert.Equal("priya", PageApp<LoanContext>.Field(card, "Loan", "RequestedBy").After);

        await Task.Delay(1100); // the apply is later than the dry run, and still writes the time people approved
        var (_, applied) = await app.ApproveAsync("marcus", card);
        Assert.Equal("Applied", applied.GetProperty("status").GetString());
        var loan = app.Read(db => db.Loans.Single());
        Assert.Equal("priya", loan.RequestedBy); // the author, although marcus applied it
        Assert.Equal(DateTimeOffset.Parse(shown, System.Globalization.CultureInfo.InvariantCulture), loan.DueAt);
        Assert.InRange(loan.DueAt, before.AddDays(14), before.AddDays(14).AddSeconds(1));
    }
}
