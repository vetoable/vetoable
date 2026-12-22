# Recipe: keep your outbox

Your app already has an outbox: it writes an event row in the same transaction as the data, and publishes it after commit.
Microsoft eShop does this with its `IntegrationEventLog`; MassTransit does it with `OutboxMessage`. Keep it. Three changes
make it work under Vetoable ([ADR 0019](../adr/0019-what-the-eshop-trial-changed.md),
[ADR 0021](../adr/0021-values-that-differ-every-run.md)).

The code on this page is the app in [`samples/Examples/AppOutbox`](../../samples/Examples/AppOutbox): a shop that keeps
eShop's event log. CI builds it and runs the commands of [A complete example](#a-complete-example) against it.

## 1. Join the transaction, write the event row in the run

Vetoable runs your method inside its own transaction: in the dry run (rolled back) and again at apply (committed). Your code
must not open a second one: EF refuses it, and Vetoable stops the run with that reason (analyzer VET011 points at it). Open
your own only when there is none, so the same method still works outside Vetoable:

<!-- snippet: samples/Examples/AppOutbox/Outbox.cs#action -->
```csharp
public sealed class PriceService(ShopContext db, IVetoableOutbox outbox, IEventBus bus)
{
    [AgentAction("catalog.update-price", Label = "Price", Category = ActionCategory.Money)]
    public async Task UpdatePrice(int productId, decimal price, string? reason = null, CancellationToken ct = default)
    {
        // Join the transaction that is already open (Vetoable's run); open your own only when there is none.
        var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;

        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        var evt = new ProductPriceChangedIntegrationEvent(Guid.NewGuid(), DateTime.UtcNow, productId, price, product.Price);
        product.Price = price;
        var row = new IntegrationEventLogEntry
        {
            EventId = evt.Id,
            EventTypeName = typeof(ProductPriceChangedIntegrationEvent).FullName!,
            CreationTime = evt.CreationDate,
            Content = JsonSerializer.Serialize(evt),
            TransactionId = db.Database.CurrentTransaction!.TransactionId.ToString(),
        };
        db.IntegrationEventLogs.Add(row);
        await db.SaveChangesAsync(ct);

        if (own is null)
        {
            // Inside Vetoable: nothing is published now. After the change is applied, the handler below publishes.
            outbox.Enqueue("publish-events", "Tell the other services about the new price");
            return;
        }
        await own.CommitAsync(ct);       // outside Vetoable: the app's own path, as before
        await own.DisposeAsync();
        await bus.PublishAsync(row.EventTypeName, row.Content, ct);
        row.State = 1;
        row.TimesSent++;
        await db.SaveChangesAsync(ct);
    }
}
```

The event row is written like any other row. It is part of the diff people approve, and it is committed together with the
price, or not at all.

## 2. Publish after commit, through a Vetoable effect

Inside a run, nothing may reach the network ([limits](../limits.md)): a publish to RabbitMQ there is stopped. So the method
plans an effect instead (`outbox.Enqueue`). After the change is applied and committed, Vetoable hands it to your handler,
which publishes the rows your app wrote:

<!-- snippet: samples/Examples/AppOutbox/Outbox.cs#handler -->
```csharp
/// <summary>After an applied change commits: publish the event-log rows not published yet.</summary>
public sealed class PublishEvents(IServiceScopeFactory scopes) : IVetoableEffectHandler
{
    public string Kind => "publish-events";

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IEventBus>();
        foreach (var row in await db.IntegrationEventLogs.Where(e => e.State == 0).ToListAsync(ct))
        {
            await bus.PublishAsync(row.EventTypeName, row.Content, ct);
            row.State = 1;               // published; a second delivery of the same message finds nothing left
            row.TimesSent++;
            await db.SaveChangesAsync(ct);
        }
    }
}
```

<!-- snippet: samples/Examples/AppOutbox/Program.cs#register -->
```csharp
builder.Services.AddScoped<PriceService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<PriceService>());
builder.Services.AddSingleton<IVetoableEffectHandler, PublishEvents>();
builder.Services.AddVetoableBackground<ShopContext>();   // delivers effects after commit; without it nothing is sent
```

`AddVetoableBackground` is required: it delivers effects. Without it nothing is sent, startup warns, `/health` is degraded,
and an applied change says "Effects will not be sent: background delivery is off." A handler may get the same message twice
(its `Id` is the key), so publish only what is not published yet.

Delivery is not instant. The background delivery looks for work every 2 seconds (`VetoableBackgroundOptions.Interval`). In one
look it sends the messages of a suggestion one after another, never two at once: first the events of the suggestion itself
(approved, applied), then its effects in the order they were planned. A message that fails holds back the ones behind it until
it is tried again. Expect the publish within about 2 seconds of the last approval.

## 3. Values that differ every run

The event row carries values that are new on every run: `Guid.NewGuid()`, `UtcNow`, the transaction id, and the same Id and
date inside the JSON `Content`. The dry run and the apply write different values. Vetoable treats them like values the
database generates: people read `(set when applied)`, and the apply is not out of date because of them.

Built in, nothing to declare:

| Table | Per-run values | Event type from |
|---|---|---|
| eShop `IntegrationEventLogEntry` | `EventId`, `CreationTime`, `TransactionId`; in `Content`: `$.Id`, `$.CreationDate` | `EventTypeName` |
| MassTransit `OutboxMessage` | `MessageId`, `SentTime`, `EnqueueTime` | `MessageType` |

For your own table, mark them in `vetoable.json`. Here the entity class is `EventLog`, with a Guid `EventId`, a date
`CreatedAt` and a JSON string `Payload`:

<!-- vetoable-json: own-event-log -->
```jsonc
"entities": {
  "EventLog": {
    "eventType": "Kind",
    "fields": {
      "EventId": { "volatile": true },
      "CreatedAt": { "volatile": true },
      "Payload": { "volatileJson": ["$.Id", "$.CreatedAt"] }
    }
  }
}
```

`eventType` names the field that holds the event's type, for the "Will notify" line below. CI runs a change through an app
with exactly this block and such a table, and without the block the same change ends out of date.

The limits are strict: only on rows the change inserts, never a key, a foreign key or a column behind a navigation, and only
values that mean nothing to people. A business value in the payload (the new price) is still compared: if it moves, the
suggestion goes out of date. Startup stops on a `volatile` it cannot accept.

## What people see

The event row reads as one line on the card, and the effect as its text:

> Price  9 → 12
> Will notify: ProductPriceChanged
> After it's applied: Tell the other services about the new price

The raw fields of the event row stay in the full diff, under More details. Your app's event-log and outbox tables are hidden
from the assistant automatically, and startup says so in the log
(`Hidden from agents as the app's event log or outbox: IntegrationEventLogEntry ...`); people still see every row a change
writes there.

## A complete example

<!-- example: samples/Examples/AppOutbox -->

The app in [`samples/Examples/AppOutbox`](../../samples/Examples/AppOutbox); CI runs it with the commands below. `Outbox.cs`
is the method and the handler quoted above. The bus is a stand-in that writes a log line instead of publishing. People are
signed in by the README's trial sign-in (`TrialSignIn.cs`, [README](../../README.md), Development only): whoever names
themselves in the header `X-Trial-User` is that person, with the role `staff`. A real app uses its own sign-in.

`Shop.cs`, the `DbContext` with the event log, and the stand-in bus:

<!-- snippet: samples/Examples/AppOutbox/Shop.cs -->
```csharp
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
}

/// <summary>The app's own outbox: the row of eShop's event log, as its EF event log writes it.</summary>
public sealed class IntegrationEventLogEntry
{
    [Key] public Guid EventId { get; set; }
    public string EventTypeName { get; set; } = "";
    public int State { get; set; }          // 0: not published yet, 1: published
    public int TimesSent { get; set; }
    public DateTime CreationTime { get; set; }
    public string Content { get; set; } = "";
    public string TransactionId { get; set; } = "";
}

public sealed record ProductPriceChangedIntegrationEvent(Guid Id, DateTime CreationDate, int ProductId, decimal NewPrice, decimal OldPrice);

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<IntegrationEventLogEntry> IntegrationEventLogs => Set<IntegrationEventLogEntry>();
}

/// <summary>The app's own message bus (RabbitMQ, Service Bus, ...).</summary>
public interface IEventBus
{
    Task PublishAsync(string eventType, string content, CancellationToken ct);
}

/// <summary>A stand-in for the bus, so the example runs alone: it logs what it would publish.</summary>
public sealed class LogBus(ILogger<LogBus> log) : IEventBus
{
    public Task PublishAsync(string eventType, string content, CancellationToken ct)
    {
        log.LogInformation("BUS published {Type}: {Content}", eventType, content);
        return Task.CompletedTask;
    }
}
```

`Program.cs`, the whole file:

<!-- snippet: samples/Examples/AppOutbox/Program.cs -->
```csharp
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Vetoable;
using Vetoable.AspNetCore;
using Vetoable.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")));
builder.Services.AddSingleton<IEventBus, LogBus>();   // your bus goes here

builder.Services.AddScoped<PriceService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<PriceService>());
builder.Services.AddSingleton<IVetoableEffectHandler, PublishEvents>();
builder.Services.AddVetoableBackground<ShopContext>();   // delivers effects after commit; without it nothing is sent
builder.Services.AddAuthorization(o => o.AddPolicy("vetoable:staff", p => p.RequireRole("staff")));

builder.Services.AddAuthentication();   // always: app.UseAuthentication() needs it in every environment
if (builder.Environment.IsDevelopment())   // the trial sign-in itself: never in production
    builder.Services.AddAuthentication("trial").AddScheme<AuthenticationSchemeOptions, TrialSignIn>("trial", null);

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
if (app.Environment.IsDevelopment())
    app.MapGet("/trial/{name}", (string name, HttpContext http) =>
    {
        http.Response.Cookies.Append("trial-user", name);   // then open /vetoable in the same browser
        return Results.Redirect("/vetoable");
    });
app.MapVetoable();          // the API, under /vetoable/
app.MapVetoableConsole();   // the page people use: /vetoable

// The app's own pages: what is in the database now, and the app's own way to change a price, outside Vetoable.
app.MapGet("/products", (ShopContext db) => db.Products.AsNoTracking().ToListAsync());
app.MapGet("/event-log", async (ShopContext db) =>
    (await db.IntegrationEventLogs.AsNoTracking().OrderBy(e => e.CreationTime).ToListAsync()).Select(e => new { e.EventTypeName, e.State, e.TimesSent }));
app.MapPost("/products/{id:int}/price/{price:decimal}", async (int id, decimal price, PriceService prices, CancellationToken ct) =>
{
    await prices.UpdatePrice(id, price, ct: ct);
    return Results.NoContent();
});

using (var scope = app.Services.CreateScope())   // makes the tables and two products, once
{
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
    db.Database.EnsureCreated();
    if (!db.Products.Any()) { db.Products.AddRange(new Product { Name = "Mug", Price = 9 }, new Product { Name = "Lamp", Price = 40 }); db.SaveChanges(); }
}

app.Run();
```

`appsettings.json`:

<!-- snippet: samples/Examples/AppOutbox/appsettings.json -->
```json
{
  "ConnectionStrings": { "Shop": "Data Source=shop.db" },
  "Vetoable": { "Approvers": ["marcus", "nora"] }
}
```

Run it from a clone of the repository:

```bash
cd samples/Examples/AppOutbox
dotnet run -- --environment Development --urls http://localhost:5178
```

The `#` lines under a command show what it answers; `...` stands for the parts left out. A line such as
`ID=<the "id" in the answer above>` is yours to fill in: put the value from that answer in place of the angle brackets.
The commands are written for bash or zsh (on Windows: Git Bash or WSL). The Windows Command Prompt and PowerShell read a
body in single quotes and a name such as `$ID` differently; the [README](../../README.md#your-first-approved-change-about-10-minutes) shows the form that works there (the body in a
file, `curl.exe`).

In a second terminal, Priya asks for a new price. The dry run wrote the event row and planned the effect, and both are in
the suggestion; the values that are new on every run read "(set when applied)":

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"catalog.update-price","arguments":{"productId":1,"price":12,"reason":"The supplier raised its price"}}'
# {"id":"<id>","action":"catalog.update-price","status":"Pending","author":"priya","initiator":"Human","requiredApprovals":2,"approvals":0, ...
# ... "entity":"IntegrationEventLogEntry" ... "kind":"Added" ... "field":"CreationTime","before":null,"after":"(set when applied)" ...
# ... "field":"TransactionId","before":null,"after":"(set when applied)" ... "notice":"Will notify: ProductPriceChanged" ...
# ... "entity":"Product" ... "field":"Price","before":"9","after":"12" ... "effects":[{"kind":"publish-events","text":"Tell the other services about the new price"}] ...
ID=<the "id" in the answer above>
curl -s http://localhost:5178/event-log
# []
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":9.0},{"id":2,"name":"Lamp","price":40.0}]
```

Nothing was written and nothing was published: the event log is empty, and the app's log has no `BUS published` line. A
price is money, so two people approve. The apply runs the method again, with a new event id, a new time and a new
transaction id, and is not out of date because of them:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":"Pending" ... "approvals":1 ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: nora" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ... "approvals":2 ... "notice":"Will notify: ProductPriceChanged" ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":12.0},{"id":2,"name":"Lamp","price":40.0}]
```

The price and the event row were committed together. Some seconds later the handler has published the row, once, and the
app's log has the line of the stand-in bus:

<!-- log: samples/Examples/AppOutbox -->
```text
BUS published ProductPriceChangedIntegrationEvent: {"Id":"<event id>","CreationDate":"<time>","ProductId":1,"NewPrice":12,"OldPrice":9.0}
```

When that line is there, the row is marked as published:

```bash
curl -s http://localhost:5178/event-log
# [{"eventTypeName":"ProductPriceChangedIntegrationEvent","state":1,"timesSent":1}]
```

The same method still works outside Vetoable. The app's own endpoint calls it directly: it opens its own transaction,
commits and publishes at once, with no suggestion and no approval:

```bash
curl -s -X POST -o /dev/null -w '%{http_code}\n' http://localhost:5178/products/2/price/45
# 204
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":12.0},{"id":2,"name":"Lamp","price":45.0}]
curl -s http://localhost:5178/event-log
# [{"eventTypeName":"ProductPriceChangedIntegrationEvent","state":1,"timesSent":1},{"eventTypeName":"ProductPriceChangedIntegrationEvent","state":1,"timesSent":1}]
```

## Limits

- A change that planned an effect is not offered for take back: a message that was published cannot be called back.
- The handler publishes every row that is not published yet, so a row left by an earlier failure goes out with the next
  delivery. If the publish succeeds and the app stops before the row is marked, the row is published again: your bus or
  its consumers must accept a repeat, as with any outbox.
- Between the commit and the publish there are up to about 2 seconds (see step 2). An app that needs the event sooner lowers
  `VetoableBackgroundOptions.Interval`.
- What the method does directly, outside its `DbContext` and the outbox, is not controlled:
  [Actions that send email, call another service or enqueue background jobs](side-effects.md).
