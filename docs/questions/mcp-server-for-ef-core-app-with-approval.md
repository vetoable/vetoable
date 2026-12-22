# MCP server for an EF Core app with approval

<!-- example: samples/Examples/McpServer -->

**Short answer.** `Vetoable.Mcp` turns the methods you marked with `[AgentAction]` into MCP tools that only *suggest*. An
agent that connects over MCP gets tools to read your model and your records, and one tool per action. Calling an action's
tool runs your method inside a transaction that is rolled back and stores the result as a suggestion; a person approves it
in your app. There is no tool that approves, rejects, applies or takes back.

In `Program.cs`, after `AddVetoable`:

<!-- snippet: samples/Examples/McpServer/Program.cs#mcp-services -->
```csharp
// The MCP server: tools that read, and one tool per action that only suggests. There is no tool that approves or applies.
// UseTokenIdentity: the agent acts for the person signed in on the request, with that person's rights.
builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithVetoableTools(o => o.UseTokenIdentity());
```

and after `app.UseAuthorization()`:

<!-- snippet: samples/Examples/McpServer/Program.cs#mcp-map -->
```csharp
app.MapMcp("/mcp").RequireAuthorization();   // the agent's door: only signed-in callers
```

## A complete example

A shop whose price can be changed by an agent over MCP, with two people approving. It is the app in
[`samples/Examples/McpServer`](../../samples/Examples/McpServer), and CI runs it with the commands below.

`Shop.cs`, the `DbContext` and the action:

<!-- snippet: samples/Examples/McpServer/Shop.cs -->
```csharp
using Microsoft.EntityFrameworkCore;
using Vetoable;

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

public sealed class CatalogService(ShopContext db)
{
    [AgentAction("catalog.price", Label = "Price", Description = "Change the price of a product", Category = ActionCategory.Money)]
    public async Task ChangePrice(int productId, decimal price, string? reason = null, CancellationToken ct = default)
    {
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Price = price;
        await db.SaveChangesAsync(ct);
    }
}
```

`Program.cs`, the whole file:

<!-- snippet: samples/Examples/McpServer/Program.cs -->
```csharp
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Vetoable.AspNetCore;
using Vetoable.Mcp;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")));

builder.Services.AddScoped<CatalogService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<CatalogService>());
builder.Services.AddAuthorization(o => o.AddPolicy("vetoable:staff", p => p.RequireRole("staff")));

// The MCP server: tools that read, and one tool per action that only suggests. There is no tool that approves or applies.
// UseTokenIdentity: the agent acts for the person signed in on the request, with that person's rights.
builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithVetoableTools(o => o.UseTokenIdentity());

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
app.MapMcp("/mcp").RequireAuthorization();   // the agent's door: only signed-in callers
app.MapVetoable();          // the API, under /vetoable/
app.MapVetoableConsole();   // the page people use to approve: /vetoable

using (var scope = app.Services.CreateScope())   // makes the tables and two products, once
{
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
    db.Database.EnsureCreated();
    if (!db.Products.Any()) { db.Products.AddRange(new Product { Name = "Mug", Price = 9 }, new Product { Name = "Lamp", Price = 40 }); db.SaveChanges(); }
}

app.Run();
```

`appsettings.json`, with the people who approve:

<!-- snippet: samples/Examples/McpServer/appsettings.json -->
```json
{
  "ConnectionStrings": { "Shop": "Data Source=shop.db" },
  "Vetoable": { "Approvers": ["marcus", "nora", "jordan"] }
}
```

**Who the agent is.** `UseTokenIdentity()` makes the agent act for the person signed in on the request, with that person's
rights, so the suggestion's author reads "priya via agent:mcp". In this example the person is signed in by the README's
trial sign-in (`TrialSignIn.cs`, [README](../../README.md), Development only): the header `X-Trial-User` names them. A real
MCP client sends a bearer token from your identity provider instead; see the limits.

Run it from a clone of the repository:

```bash
cd samples/Examples/McpServer
dotnet run -- --environment Development --urls http://localhost:5178
```

The `#` lines under a command show what it answers; `...` stands for the parts left out. A line such as
`ID=<the "id" in the answer above>` is yours to fill in: put the value from that answer in place of the angle brackets.
The commands are written for bash or zsh (on Windows: Git Bash or WSL). The Windows Command Prompt and PowerShell read a
body in single quotes and a name such as `$ID` differently; the [README](../../README.md#your-first-approved-change-about-10-minutes) shows the form that works there (the body in a
file, `curl.exe`).

In a second terminal, speak MCP with `curl` (an MCP client does the same). Without a sign-in the server answers 401. With
one, it lists the tools:

```bash
curl -s -o /dev/null -w '%{http_code}\n' -X POST http://localhost:5178/mcp -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
# 401
curl -s -X POST http://localhost:5178/mcp -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
# ... "name":"describe_model" ... "name":"describe_entity" ... "name":"query" ... "name":"get" ... "name":"vetoable_changeset_status" ...
# ... "name":"catalog_price","description":"PROPOSE: Change the price of a product. Nothing changes until people approve it; you get a ChangeSet id and the diff." ...
```

The agent calls the action's tool. The answer is a suggestion that waits, and the price has not changed:

```bash
curl -s -X POST http://localhost:5178/mcp -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" -d '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"catalog_price","arguments":{"productId":1,"price":12}}}'
# ... changeSetId ... Pending ... requiredApprovals ... Waiting for human approval. You cannot approve it. ...
curl -s -X POST http://localhost:5178/mcp -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" -d '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get","arguments":{"entity":"Product","key":"1"}}}'
# ... Mug ... 9.0 ...
```

There is no tool to approve with:

```bash
curl -s -X POST http://localhost:5178/mcp -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" -d '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"approve","arguments":{}}}'
# ... "error" ... Unknown tool: ...
```

People approve in the app: in the console (`http://localhost:5178/trial/marcus` signs Marcus in and opens it), or over the
API as here. A price is money, so it takes two:

```bash
curl -s http://localhost:5178/vetoable/changesets -H "X-Trial-User: marcus"
# {"items":[{"id":"<id>","action":"catalog.price","status":"Pending","author":"priya via agent:mcp","initiator":"Agent","requiredApprovals":2,"approvals":0, ...
ID=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":"Pending" ... "approvals":1 ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: nora" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ... "approvals":2 ...
curl -s -X POST http://localhost:5178/mcp -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" -d '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"get","arguments":{"entity":"Product","key":"1"}}}'
# ... Mug ... 12.0 ...
```

## Limits

- **Sign-in is your app's.** Vetoable issues no tokens and signs nobody in. The example's header sign-in is for trying on
  your own machine. In a real app the MCP endpoint is protected by your authentication (`RequireAuthorization()` on
  `MapMcp`), and `UseTokenIdentity()` reads the person from the token: the `sub` claim of a user's own sign-in. A token
  issued for another agent is refused.
- **A tool call that fails is in your app's log.** The agent is told only "The action failed. People can see the details
  in the log."; the log (category `Vetoable.Tools`) has the tool's name and the exception. A refusal the agent is told in
  words (a right it lacks, a rule of yours, an argument of the wrong type) is logged too, as information. For an MCP
  client both are errors (`isError`).
- **The tools are fixed when the app starts**: the read tools and one tool per action the agent's profile allows. With the
  built-in rights (`Vetoable:Approvers`) every action is allowed; with your own authorizer an agent needs a profile in
  `vetoable.json` ([reference](../reference/vetoable-json.md#agents)).
- **The agent reads what its person may read.** Hidden entities and fields are never shown to it and sensitive values are
  masked ([Who can do what](../who-can-do-what.md#masking)).
- **Vetoable sees only its own tools.** Another MCP server or tool that writes to the same database is outside it.
- The example uses the MCP SDK's HTTP transport in stateless mode, so that plain `curl` calls work. Other transports are
  the MCP SDK's own and are not covered here.
- Vetoable works with EF Core 10 or 11 on .NET 10 or later and is a preview, not for production yet ([README](../../README.md)).
