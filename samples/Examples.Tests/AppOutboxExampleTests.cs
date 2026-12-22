extern alias appoutbox;

using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable;

namespace Examples.Tests;

/// <summary>
/// docs/recipes/app-outbox.md: the app of samples/Examples/AppOutbox run with the page's commands, and the page's own
/// vetoable.json block for "your own table" run through a small app that has such a table.
/// </summary>
public class AppOutboxExampleTests
{
    private const string Page = "docs/recipes/app-outbox.md";

    [Fact]
    public async Task The_event_row_is_in_the_suggestion_committed_with_the_price_and_published_once_after_the_apply()
    {
        await using var app = new ExampleApp<appoutbox::Program>();
        var http = app.CreateClient();
        var answers = await DocScript.RunAsync(Page, http, async (command, answer) =>
        {
            if (command == 1)
            {
                // "the values that are new on every run read (set when applied)": the key, the time, the transaction, and the same id and date inside Content.
                var card = JsonDocument.Parse(answer).RootElement;
                Assert.Equal("(set when applied)", PageApp<DbContext>.Field(card, "IntegrationEventLogEntry", "CreationTime").After);
                Assert.Equal("(set when applied)", PageApp<DbContext>.Field(card, "IntegrationEventLogEntry", "TransactionId").After);
                Assert.Equal("""{"Id":"(set when applied)","CreationDate":"(set when applied)","ProductId":1,"NewPrice":12,"OldPrice":9.0}""",
                    PageApp<DbContext>.Field(card, "IntegrationEventLogEntry", "Content").After);
            }
            if (command == 3) // "Nothing was written and nothing was published"
            {
                await Task.Delay(500); // several rounds of the delivery (50 ms each here)
                Assert.DoesNotContain(app.Log, l => l.Contains("BUS published"));
            }
            if (command == 6) // "Some seconds later the handler has published the row": wait for what the next command of the page reads
            {
                await app.LoggedAsync("BUS published");
                for (var until = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < until && !(await http.GetStringAsync("/event-log")).Contains("\"state\":1"); await Task.Delay(50)) { }
            }
        });
        Assert.Equal(10, answers.Count);

        // The line the page shows, for the applied change; and the second one of the app's own path. Each change was published once.
        var shown = Assert.Single(DocScript.LogLines(Page));
        var published = app.Log.Where(l => l.Contains("BUS published")).ToList();
        Assert.Equal(2, published.Count);
        Assert.True(DocScript.Shows(published[0], shown), $"the page shows\n  {shown}\nbut the log says\n  {published[0]}");
        Assert.Contains("\"ProductId\":2,\"NewPrice\":45,\"OldPrice\":40.0", published[1]);

        // "A handler may get the same message twice ... publish only what is not published yet": a second delivery finds nothing left.
        var handler = app.Services.GetServices<IVetoableEffectHandler>().Single(h => h.Kind == "publish-events");
        await handler.HandleAsync(new OutboxMessage("again", Guid.NewGuid(), "publish-events", "Tell the other services about the new price", "{}"), default);
        Assert.Equal(2, app.Log.Count(l => l.Contains("BUS published")));

        // "startup says so in the log": the line the page quotes the start of.
        const string hidden = "Hidden from agents as the app's event log or outbox: IntegrationEventLogEntry";
        Assert.Contains(hidden, DocScript.Read(Page));
        Assert.Contains(app.Log, l => l.Contains(hidden));

        // "A change that planned an effect is not offered for take back."
        var id = JsonDocument.Parse(answers[0]).RootElement.GetProperty("id").GetString();
        http.DefaultRequestHeaders.Add("X-Trial-User", "marcus");
        var card = JsonDocument.Parse(await http.GetStringAsync($"/vetoable/changesets/{id}")).RootElement;
        Assert.False(card.GetProperty("canTakeBack").GetBoolean());
    }

    // ---- "For your own table, mark them in vetoable.json": the block of the page, on an app whose event log is its own class.

    public sealed class Item { public int Id { get; set; } public string Name { get; set; } = ""; public decimal Price { get; set; } }

    /// <summary>"the entity class is EventLog, with a Guid EventId, a date CreatedAt and a JSON string Payload".</summary>
    public sealed class EventLog
    {
        [Key] public int Id { get; set; }
        public Guid EventId { get; set; }
        public string Kind { get; set; } = "";
        public DateTimeOffset CreatedAt { get; set; }
        public string Payload { get; set; } = "";
    }

    public sealed class OwnLogContext(DbContextOptions<OwnLogContext> options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();
        public DbSet<EventLog> EventLog => Set<EventLog>();
    }

    public sealed class Prices(OwnLogContext db)
    {
        [AgentAction("prices.change", Label = "Price")]
        public async Task Change(int itemId, decimal price, CancellationToken ct = default)
        {
            var item = await db.Items.SingleAsync(i => i.Id == itemId, ct);
            item.Price = price;
            var (id, at) = (Guid.NewGuid(), DateTimeOffset.UtcNow); // new on every run
            db.EventLog.Add(new EventLog { EventId = id, Kind = "Shop.Events.ItemPriceChanged", CreatedAt = at, Payload = JsonSerializer.Serialize(new { Id = id, CreatedAt = at, Item = item.Name, NewPrice = price }) });
            await db.SaveChangesAsync(ct);
        }
    }

    private static Task<PageApp<OwnLogContext>> OwnLogApp(string? json) => PageApp<OwnLogContext>.StartAsync(json,
        v => v.AddActions<Prices>(), db => db.Items.Add(new Item { Name = "Mug", Price = 9 }), services: s => s.AddScoped<Prices>());

    [Fact]
    public async Task With_the_pages_block_the_values_of_an_own_event_table_read_set_when_applied_and_the_apply_is_not_out_of_date()
    {
        await using var app = await OwnLogApp(DocJson.File(Page, "own-event-log"));
        var (status, card) = await app.SuggestAsync("priya", "prices.change", new { itemId = 1, price = 12 });
        Assert.Equal(201, status);
        Assert.Equal("(set when applied)", PageApp<OwnLogContext>.Field(card, "EventLog", "EventId").After);
        Assert.Equal("(set when applied)", PageApp<OwnLogContext>.Field(card, "EventLog", "CreatedAt").After);
        // The paths of volatileJson are replaced; the business value in the payload stays, and is compared.
        Assert.Equal("""{"Id":"(set when applied)","CreatedAt":"(set when applied)","Item":"Mug","NewPrice":12}""", PageApp<OwnLogContext>.Field(card, "EventLog", "Payload").After);
        // "eventType names the field that holds the event's type, for the Will notify line"
        Assert.Equal("Will notify: ItemPriceChanged", card.GetProperty("changes").EnumerateArray().Single(c => c.GetProperty("entity").GetString() == "EventLog").GetProperty("notice").GetString());

        var (_, applied) = await app.ApproveAsync("marcus", card);
        Assert.Equal("Applied", applied.GetProperty("status").GetString());
        Assert.Equal((12m, 1), app.Read(db => (db.Items.Single().Price, db.EventLog.Count())));
    }

    /// <summary>The block is what makes the difference: the same app without it cannot apply the change, and nothing is written.</summary>
    [Fact]
    public async Task Without_the_block_the_same_change_ends_out_of_date()
    {
        await using var app = await OwnLogApp(null);
        var (status, card) = await app.SuggestAsync("priya", "prices.change", new { itemId = 1, price = 12 });
        Assert.Equal(201, status);
        var (_, applied) = await app.ApproveAsync("marcus", card);
        Assert.Equal("Stale", applied.GetProperty("status").GetString());
        Assert.Equal((9m, 0), app.Read(db => (db.Items.Single().Price, db.EventLog.Count())));
    }

    /// <summary>"A business value in the payload ... is still compared: if it moves, the suggestion goes out of date."</summary>
    [Fact]
    public async Task A_business_value_in_the_payload_that_moved_makes_the_suggestion_out_of_date()
    {
        await using var app = await OwnLogApp(DocJson.File(Page, "own-event-log"));
        var (_, card) = await app.SuggestAsync("priya", "prices.change", new { itemId = 1, price = 12 });
        Assert.Contains("\"Item\":\"Mug\"", PageApp<OwnLogContext>.Field(card, "EventLog", "Payload").After);

        app.Read(db => { db.Items.Single().Name = "Cup"; return db.SaveChanges(); }); // the payload the apply writes now names another item

        var (_, applied) = await app.ApproveAsync("marcus", card);
        Assert.Equal("Stale", applied.GetProperty("status").GetString());
        Assert.Equal((9m, 0), app.Read(db => (db.Items.Single().Price, db.EventLog.Count())));
    }
}
