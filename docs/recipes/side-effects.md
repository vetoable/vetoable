# Actions that send email, call another service or enqueue background jobs

<!-- example: samples/Examples/SideEffects -->

An action is your own method, and Vetoable runs it twice: once as a dry run, to show people what it would do, and once at
apply. A method that only writes rows needs nothing more. A method that also sends an email, calls another service or starts a
job needs one decision from you: when that happens.

## What the dry run takes back, and what it does not

- **Taken back: rows.** Everything the method writes through the run's own `DbContext` with `SaveChanges`. The dry run is a
  database transaction that is rolled back; Vetoable records what it would have written and nothing stays.
- **Stopped before it happens: connections.** While an action runs, in the dry run and at apply, its code cannot reach the
  network. A connection or a name lookup (`HttpClient`, `SmtpClient`, MailKit, gRPC, RabbitMQ, Service Bus, Redis, a raw
  socket) is stopped before any byte is sent. The run ends with a plain reason and no suggestion is made
  ([Limits](../limits.md#the-network-guard)).
- **Not taken back, and not seen in v0.1:** work the action hands off its own flow (a background queue, a hosted service, a
  timer without context), native network code, UDP sends without a connect, named pipes, files and started processes. A
  rollback takes back rows of the run's own transaction. It does not take back a job that was queued somewhere else or a
  file that was written, and those would happen in the dry run, before anyone approved.

The guard is a net, not the way to write the action: the thread that tried to connect stays blocked until the application
restarts, and after 4 of them Vetoable refuses new suggestions until a restart. Write the action so that nothing tries to
leave. Analyzer VET010 points at direct senders in action classes; `vetoable init` makes it a build error.

## 1. Plan it in the action, deliver it after apply

Take `IVetoableOutbox` (namespace `Vetoable`) in the constructor of the action's class and call
`outbox.Enqueue(kind, description, payloadJson)` where you would have sent the email, called the service or queued the job.

- In the dry run the effect is only planned. People read its description on the card, under "After it’s applied", next to
  the rows that change.
- At apply the planned effect is written in the same transaction as the data: both are kept, or neither.
- After that transaction commits, Vetoable hands the effect to your `IVetoableEffectHandler` with the same `Kind`. The handler
  runs outside any run, so it may use the network.
- `AddVetoableBackground<YourContext>()` is required: it delivers. Without it nothing is sent, startup warns, `/health` is
  degraded, and an applied change says "Effects will not be sent: background delivery is off."
- Delivery is at least once, and in order within one change. A handler may get the same message twice; `message.Id` is the
  same both times, so use it as the key that makes a second delivery harmless. A handler that throws is tried again later,
  with a growing pause; after 8 attempts (the default, `VetoableBackgroundOptions.MaxAttempts`) Vetoable stops trying and
  records that.

The same method still works when your own page calls it outside Vetoable. There `Enqueue` adds a row to your `DbContext`,
your own `SaveChanges` saves it with your data, and it is delivered by the same background delivery. That is why the example
calls `Enqueue` before `SaveChangesAsync`.

## 2. Your app already has an outbox

Keep it: [Recipe: keep your outbox](app-outbox.md).

## 3. Last resort: skip it in the dry run

For something the guards do not see and that cannot wait for a handler (a line in a local file, say), the action can ask
which run it is in. Take `VetoableExecutionContext` (namespace `Vetoable.EntityFrameworkCore`) in the constructor; its `Mode`
is `ExecutionMode.DryRun` in the dry run, `ExecutionMode.Apply` at apply and `ExecutionMode.Normal` when your own code
calls the method outside Vetoable ([reference](../reference/execution-context.md)):

<!-- snippet: samples/Examples/SideEffects/Shop.cs#mode -->
```csharp
// Last resort, for something the guards do not see and that cannot wait for a handler: skip it in the dry run.
// At apply this line runs before the commit, so it also happens when the suggestion ends out of date.
if (run.Mode != ExecutionMode.DryRun)
    await File.AppendAllTextAsync("price-changes.txt", $"{product.Name}: {price}{Environment.NewLine}", ct);
```

What it does not give you:

- At apply the line runs before the commit. If the data moved and the suggestion ends out of date, the transaction is rolled
  back and the side effect has happened anyway.
- At apply the method runs once when nothing goes wrong. One runner applies a suggestion at a time: a second request, the
  background apply of `AddVetoableBackground` or another instance of your app that comes while it is being applied runs
  nothing. The method runs again only after an attempt that did not finish: it failed for a passing reason (a deadlock, a
  timeout) and is tried again, the request was cancelled, the app stopped in the middle, or the method was still running
  when its claim ran out (`ApplyLease`, 2 minutes by default). Its rows are kept once; what it did directly has happened
  each time ([Limits](../limits.md#approvals-and-apply)).
- People do not see it on the card. Only planned effects are shown to approvers.
- It does not make a direct send work: connections are stopped at apply too.
- Use it only to skip something outside the database. If the two runs write different rows, the suggestion ends out of date
  and nothing is applied.

Prefer step 1 wherever you can.

## A complete example

A small shop with one action: a price change that plans an email, a call to another service and a background job. It is the
app in [`samples/Examples/SideEffects`](../../samples/Examples/SideEffects), and CI runs it with the commands below. People
are signed in by the README's trial sign-in (`TrialSignIn.cs`, [README](../../README.md), Development only): whoever names
themselves in the header `X-Trial-User` is that person. A real app uses its own sign-in.

`Shop.cs`, the model, the action and the three handlers:

<!-- snippet: samples/Examples/SideEffects/Shop.cs -->
```csharp
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Vetoable;
using Vetoable.EntityFrameworkCore;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
}

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
}

/// <summary>The action: it changes the price and plans three things for after the change is applied.</summary>
public sealed class CatalogService(ShopContext db, IVetoableOutbox outbox, VetoableExecutionContext run)
{
    [AgentAction("catalog.price", Label = "Price", Category = ActionCategory.Money)]
    public async Task ChangePrice(int productId, decimal price, string? reason = null, CancellationToken ct = default)
    {
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Price = price;

        // Planned, not done: people read these three lines on the card, and the handlers below run only after the apply commits.
        var payload = JsonSerializer.Serialize(new { productId, price });
        outbox.Enqueue("email", $"Email the shop team: {product.Name} now costs {price}", payload);
        outbox.Enqueue("pricing-service", "Tell the pricing service about the new price", payload);
        outbox.Enqueue("job", "Rebuild the search index for this product", payload);
        await db.SaveChangesAsync(ct);

        // Last resort, for something the guards do not see and that cannot wait for a handler: skip it in the dry run.
        // At apply this line runs before the commit, so it also happens when the suggestion ends out of date.
        if (run.Mode != ExecutionMode.DryRun)
            await File.AppendAllTextAsync("price-changes.txt", $"{product.Name}: {price}{Environment.NewLine}", ct);
    }
}

/// <summary>An email. Put your SMTP client or mail API where the log line is.</summary>
public sealed class SendEmail(ILogger<SendEmail> log) : IVetoableEffectHandler
{
    public string Kind => "email";

    public Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        log.LogInformation("EMAIL {Id}: {Text}", message.Id, message.Description);   // message.Id is the same on a second delivery
        return Task.CompletedTask;
    }
}

/// <summary>A call to another service. An exception here means "not delivered": Vetoable tries again later.</summary>
public sealed class CallPricingService(IHttpClientFactory http, IConfiguration config) : IVetoableEffectHandler
{
    public string Kind => "pricing-service";

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, config["PricingService:Url"])
        {
            Content = new StringContent(message.PayloadJson, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", message.Id);   // lets the other service drop a second delivery
        using var response = await http.CreateClient().SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>A background job: the handler hands it to the app's own queue, after the change is in the database.</summary>
public sealed class EnqueueJob(JobQueue jobs) : IVetoableEffectHandler
{
    public string Kind => "job";

    public Task HandleAsync(OutboxMessage message, CancellationToken ct) =>
        jobs.Channel.Writer.WriteAsync(message.PayloadJson, ct).AsTask();
}

/// <summary>The app's own job queue and its worker (yours may be a job library).</summary>
public sealed class JobQueue
{
    public Channel<string> Channel { get; } = System.Threading.Channels.Channel.CreateUnbounded<string>();
}

public sealed class JobWorker(JobQueue jobs, ILogger<JobWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in jobs.Channel.Reader.ReadAllAsync(stoppingToken))
            log.LogInformation("JOB rebuild search index: {Job}", job);
    }
}
```

`Program.cs`, the whole file:

<!-- snippet: samples/Examples/SideEffects/Program.cs -->
```csharp
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Vetoable;
using Vetoable.AspNetCore;
using Vetoable.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")));

builder.Services.AddScoped<CatalogService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<CatalogService>());
builder.Services.AddAuthorization(o => o.AddPolicy("vetoable:staff", p => p.RequireRole("staff")));

// What delivers the planned effects after an applied change commits. Without AddVetoableBackground nothing is sent.
builder.Services.AddSingleton<IVetoableEffectHandler, SendEmail>();
builder.Services.AddSingleton<IVetoableEffectHandler, CallPricingService>();
builder.Services.AddSingleton<IVetoableEffectHandler, EnqueueJob>();
builder.Services.AddVetoableBackground<ShopContext>();

// The app's own pieces the handlers use.
builder.Services.AddHttpClient();
builder.Services.AddSingleton<JobQueue>();
builder.Services.AddHostedService<JobWorker>();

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

// A stand-in for the other service, so the example runs alone: it logs what it receives.
app.MapPost("/pricing-hook", async (HttpRequest request, ILogger<Program> log) =>
{
    using var reader = new StreamReader(request.Body);
    log.LogInformation("PRICING SERVICE received {Body} (key {Key})", await reader.ReadToEndAsync(), request.Headers["Idempotency-Key"].ToString());
    return Results.Ok();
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

<!-- snippet: samples/Examples/SideEffects/appsettings.json -->
```json
{
  "ConnectionStrings": { "Shop": "Data Source=shop.db" },
  "Vetoable": { "Approvers": ["marcus", "nora", "jordan"] },
  "PricingService": { "Url": "http://localhost:5178/pricing-hook" }
}
```

Run it from a clone of the repository:

```bash
cd samples/Examples/SideEffects
dotnet run -- --environment Development --urls http://localhost:5178
```

The `#` lines under a command show what it answers; `...` stands for the parts left out. A line such as
`ID=<the "id" in the answer above>` is yours to fill in: put the value from that answer in place of the angle brackets.
The commands are written for bash or zsh (on Windows: Git Bash or WSL). The Windows Command Prompt and PowerShell read a
body in single quotes and a name such as `$ID` differently; the [README](../../README.md#your-first-approved-change-about-10-minutes) shows the form that works there (the body in a
file, `curl.exe`).

In a second terminal, ask for a new price as Priya:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"catalog.price","arguments":{"productId":1,"price":12}}'
# {"id":"<id>","action":"catalog.price","status":"Pending","author":"priya","initiator":"Human","requiredApprovals":2,"approvals":0, ...
# ... "effects":[{"kind":"email","text":"Email the shop team: Mug now costs 12"},{"kind":"pricing-service","text":"Tell the pricing service about the new price"},{"kind":"job","text":"Rebuild the search index for this product"}] ...
```

The answer lists the three planned effects. Nothing was sent: the app's log has no `EMAIL`, `PRICING SERVICE` or `JOB` line,
and there is no file `price-changes.txt`. A price is money, so two people approve, Marcus and Nora:

```bash
ID=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":"Pending" ... "approvals":1 ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: nora" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ... "approvals":2 ...
```

Within about 2 seconds (the background delivery looks every 2 seconds, `VetoableBackgroundOptions.Interval`, and sends a
suggestion's effects one after another in the same look) the app's log has the three deliveries, among the lines of EF Core (`<id>` is the suggestion's id
without its dashes):

<!-- log: samples/Examples/SideEffects -->
```text
EMAIL <id>:0: Email the shop team: Mug now costs 12
PRICING SERVICE received {"productId":1,"price":12} (key <id>:1)
JOB rebuild search index: {"productId":1,"price":12}
```

The stand-in for the pricing service is the `/pricing-hook` route of the same app. `price-changes.txt` now has the line
`Mug: 12`, written at apply, once: the request with the last approval applied the change, and the background apply of
`AddVetoableBackground` does not start a second run beside it. The line would be there a second time only after an apply
that did not finish, for example if the app had stopped in the middle of it and the change was applied after a restart. The
three planned effects are written with the rows, so a second run cannot plan them again. That is the difference between
step 1 and step 3.

A change that planned effects is not offered for take back: an email that was sent cannot be called back.

```bash
curl -s http://localhost:5178/vetoable/changesets/$ID -H "X-Trial-User: nora"
# ... "status":"Applied" ... "canTakeBack":false ... "noTakeBack":{"code":"messages-sent" ...
```

To let people take such a change back, name the action that does it: `[AgentAction("catalog.price", Undo = "catalog.price-back")]`.
Vetoable then suggests that action with the same arguments, and people approve it like any other.

## Limits

- Jobs enqueued through a separate database connection (a job library that keeps its jobs in its own storage) are outside the
  dry run's transaction (the rehearsal): its rollback does not remove them, so enqueue them from an effect handler. A new
  network connection is stopped by the guard; a write the guards do not see (a job store in a SQLite file of its own, work
  handed to another thread) stays ([Limits](../limits.md#the-network-guard)).
- A handler is your code and runs after the commit. If it keeps failing, the change stays applied and the effect is not
  delivered; Vetoable records that after the last attempt.
- An effect's text and payload are fixed when people approve. A handler should send what the message holds, not read the
  rows again and send something else.
- Vetoable works with EF Core 10 or 11 on .NET 10 or later and is a preview, not for production yet ([README](../../README.md)).
