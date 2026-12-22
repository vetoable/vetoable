# Human approval for AI agent database writes in .NET

<!-- example: samples/Examples/HumanApproval -->

**Short answer.** Do not give the agent a tool that writes. Give it a tool that only suggests, and let a person decide.
With Vetoable in an ASP.NET Core app on EF Core:

1. You mark one of your own methods with `[AgentAction]`. It stays your code, with your rules.
2. Vetoable gives the agent a tool for that method. Calling the tool runs the method inside a database transaction that is
   rolled back, and stores what it would have written as a *suggestion*. Nothing in your data has changed.
3. A person reads the suggestion (which record, which field, before and after) and approves or rejects it. The agent has no
   tool that approves, and the person who asked never approves their own.
4. On the last approval Vetoable runs the method again and keeps the result only if it writes exactly what was approved.

The agent can be the built-in assistant (this page: your own `IChatClient`, registered with `AddVetoableAgent`) or any agent
over MCP ([MCP server for an EF Core app with approval](mcp-server-for-ef-core-app-with-approval.md)).

## A complete example

A shop with a stock count, and an assistant that may suggest a restock. It is the app in
[`samples/Examples/HumanApproval`](../../samples/Examples/HumanApproval), and CI runs it with the commands below. People are
signed in by the README's trial sign-in (`TrialSignIn.cs`, [README](../../README.md), Development only): whoever names
themselves in the header `X-Trial-User` is that person. A real app uses its own sign-in.

`Shop.cs`, the `DbContext` and the action:

<!-- snippet: samples/Examples/HumanApproval/Shop.cs -->
```csharp
using Microsoft.EntityFrameworkCore;
using Vetoable;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Stock { get; set; }
}

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
}

/// <summary>Your own business code. The attribute makes the method something the assistant may suggest, never do.</summary>
public sealed class StockService(ShopContext db)
{
    [AgentAction("stock.add", Label = "Restock", Description = "Add units to the stock of a product")]
    public async Task Add(int productId, int quantity, CancellationToken ct = default)
    {
        if (quantity is < 1 or > 1000) throw new BusinessRuleException("A restock is 1 to 1000 units.");   // your rule: the assistant gets these words
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Stock += quantity;
        await db.SaveChangesAsync(ct);
    }
}
```

`Program.cs`, the whole file:

<!-- snippet: samples/Examples/HumanApproval/Program.cs -->
```csharp
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Vetoable.Agent;
using Vetoable.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")));

builder.Services.AddScoped<StockService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<StockService>());
builder.Services.AddAuthorization(o => o.AddPolicy("vetoable:staff", p => p.RequireRole("staff")));

// The built-in assistant. Its only way to change data is to suggest a call of StockService.Add.
builder.Services.AddSingleton<IChatClient, StandInModel>();   // your model goes here
builder.Services.AddVetoableAgent();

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

app.MapGet("/products", (ShopContext db) => db.Products.AsNoTracking().ToListAsync());   // the app's own page: what is in the database now

using (var scope = app.Services.CreateScope())   // makes the tables and two products, once
{
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
    db.Database.EnsureCreated();
    if (!db.Products.Any()) { db.Products.AddRange(new Product { Name = "Mug", Stock = 5 }, new Product { Name = "Lamp", Stock = 2 }); db.SaveChanges(); }
}

app.Run();
```

`appsettings.json`, with the people who approve:

<!-- snippet: samples/Examples/HumanApproval/appsettings.json -->
```json
{
  "ConnectionStrings": { "Shop": "Data Source=shop.db" },
  "Vetoable": { "Approvers": ["marcus", "nora"] }
}
```

`StandInModel.cs` stands in for a model, so the example runs without an API key. It understands one sentence and calls the
tool `stock_add`, which Vetoable made from `StockService.Add`. With a real model you delete this file and register your
`IChatClient`:

<!-- snippet: samples/Examples/HumanApproval/StandInModel.cs -->
```csharp
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

/// <summary>
/// Stands in for a model so the example runs without an API key: it understands "add N to product P" and calls the tool
/// Vetoable made from StockService.Add. Register any real IChatClient instead; nothing else changes.
/// </summary>
public sealed class StandInModel : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var last = messages.Last();
        if (last.Role == ChatRole.Tool)   // the tool answered: a suggestion that waits, or a refusal in your app's words
            return Say(last.Contents.OfType<FunctionResultContent>().Any(r => $"{r.Result}".Contains("\"error\""))
                ? "The app refused that, so I suggested nothing."
                : "I suggested it. A person has to approve it before anything changes.");
        var ask = Regex.Match(last.Text, @"add (\d+) to product (\d+)", RegexOptions.IgnoreCase);
        if (!ask.Success) return Say("Try: add 20 to product 1");
        var arguments = new Dictionary<string, object?> { ["productId"] = int.Parse(ask.Groups[2].Value), ["quantity"] = int.Parse(ask.Groups[1].Value) };
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call-1", "stock_add", arguments)])));
    }

    private static Task<ChatResponse> Say(string text) => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}
```

Run it from a clone of the repository:

```bash
cd samples/Examples/HumanApproval
dotnet run -- --environment Development --urls http://localhost:5178
```

The `#` lines under a command show what it answers; `...` stands for the parts left out. A line such as
`ID=<the "id" in the answer above>` is yours to fill in: put the value from that answer in place of the angle brackets.
The commands are written for bash or zsh (on Windows: Git Bash or WSL). The Windows Command Prompt and PowerShell read a
body in single quotes and a name such as `$ID` differently; the [README](../../README.md#your-first-approved-change-about-10-minutes) shows the form that works there (the body in a
file, `curl.exe`).

In a second terminal, Priya starts a conversation with the assistant and asks for a restock:

```bash
curl -s -X POST http://localhost:5178/vetoable/agents/chat/conversations -H "X-Trial-User: priya" -H "X-Vetoable-Request: 1"
# {"id":"<conversation>","audience":"staff","agent":"agent:assistant", ...
CHAT=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/agents/chat/conversations/$CHAT/messages -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"clientMessageId":"1","text":"add 20 to product 1"}'
# ... "kind":"step" ... "name":"stock_add" ... "kind":"change-ref" ... "changeSetId":"<id>" ...
# ... "text":"I suggested it. A person has to approve it before anything changes." ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","stock":5},{"id":2,"name":"Lamp","stock":2}]
```

The assistant called the tool, a suggestion exists, and the Mug still has 5 in stock. Marcus is one of the approvers; the
suggestion waits for him. Priya asked for it, so she cannot approve it:

```bash
curl -s http://localhost:5178/vetoable/changesets -H "X-Trial-User: marcus"
# {"items":[{"id":"<id>","action":"stock.add","status":"Pending","author":"priya via agent:assistant","initiator":"Agent","requiredApprovals":1,"approvals":0, ...
# ... "field":"Stock","before":"5","after":"25" ...
ID=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: priya" -H "X-Vetoable-Request: 1"
# {"title":"Forbidden","status":403,"detail":"The author may not decide on own ChangeSet.", ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ... "approvals":1 ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","stock":25},{"id":2,"name":"Lamp","stock":2}]
```

Marcus can do the same in a browser: open `http://localhost:5178/trial/marcus`, which signs him in and opens the console
at `/vetoable`, and click **Approve** on the card.

Your own rule holds for the assistant too. `StockService.Add` refuses more than 1000 units; the assistant gets the words of
the rule and no suggestion is made:

```bash
curl -s -X POST http://localhost:5178/vetoable/agents/chat/conversations/$CHAT/messages -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"clientMessageId":"2","text":"add 5000 to product 1"}'
# ... "kind":"refused","text":"A restock is 1 to 1000 units." ...
```

## Limits

- Vetoable controls the actions you register, nothing else. If the agent also has a database connection, another tool or
  an endpoint that writes, those writes are not suggestions and nobody approves them.
- An action changes data only through its `DbContext` and `SaveChanges`. Raw SQL, `ExecuteUpdate` and a second `DbContext`
  inside an action are refused ([Limits](../limits.md#the-command-guard)).
- Email, calls to other services and jobs need the outbox, or they would happen in the dry run:
  [Actions that send email, call another service or enqueue background jobs](../recipes/side-effects.md).
- The assistant acts with the rights of the person it works for, never more. Who may ask and who may approve comes from your
  app ([Who can do what](../who-can-do-what.md)); the `Vetoable:Approvers` list here is the simple start.
- The built-in assistant keeps its conversations in memory unless you register a store, and it may make at most 5 suggestions
  per run ([Limits](../limits.md#the-built-in-assistants-proposal-limit)).
- The stand-in model of the example is not a model. What a real model asks for is its own; what Vetoable guarantees is that
  whatever it asks for becomes a suggestion a person decides on.
- Vetoable works with EF Core 10 or 11 on .NET 10 or later and is a preview, not for production yet ([README](../../README.md)).
