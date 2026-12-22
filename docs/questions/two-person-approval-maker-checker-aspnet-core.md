# Two-person approval (maker-checker) for data changes in ASP.NET Core

<!-- example: samples/Examples/TwoPersonApproval -->

**Short answer.** With Vetoable a change to data is a *suggestion* made by one person (the maker) and applied only after
other people (the checkers) approve it. The rules are in the library, not in your pages:

- The one who asked never approves their own suggestion, also when an assistant asked for them.
- An action says how many approvals it needs. `Category = ActionCategory.Money` needs two by default;
  `[RequiresApproval(2)]` asks for two on any action. Each approval must come from a different person.
- Who may approve comes from your app: a list of user ids to start with, your roles or your users table later
  ([Who can do what](../who-can-do-what.md)).
- The last approval applies the change: Vetoable runs your method again and keeps the result only if it writes exactly what
  the approvers saw.

## A complete example

A shop where a price change and a removal each need two approvals. It is the app in
[`samples/Examples/TwoPersonApproval`](../../samples/Examples/TwoPersonApproval), and CI runs it with the commands below.
People are signed in by the README's trial sign-in (`TrialSignIn.cs`, [README](../../README.md), Development only): whoever
names themselves in the header `X-Trial-User` is that person. A real app uses its own sign-in.

`Shop.cs`, the `DbContext` and the two actions:

<!-- snippet: samples/Examples/TwoPersonApproval/Shop.cs -->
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
    // Money: two approvals by default.
    [AgentAction("catalog.price", Label = "Price", Category = ActionCategory.Money)]
    public async Task ChangePrice(int productId, decimal price, string? reason = null, CancellationToken ct = default)
    {
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Price = price;
        await db.SaveChangesAsync(ct);
    }

    // Any other action: say how many people must approve.
    [AgentAction("catalog.remove", Label = "Remove from the catalog"), RequiresApproval(2)]
    public async Task Remove(int productId, CancellationToken ct = default)
    {
        db.Products.Remove(await db.Products.SingleAsync(p => p.Id == productId, ct));
        await db.SaveChangesAsync(ct);
    }
}
```

`Program.cs`, the whole file:

<!-- snippet: samples/Examples/TwoPersonApproval/Program.cs -->
```csharp
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Vetoable.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")));

builder.Services.AddScoped<CatalogService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<CatalogService>());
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

app.MapGet("/products", (ShopContext db) => db.Products.AsNoTracking().ToListAsync());   // the app's own page: what is in the database now

using (var scope = app.Services.CreateScope())   // makes the tables and two products, once
{
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
    db.Database.EnsureCreated();
    if (!db.Products.Any()) { db.Products.AddRange(new Product { Name = "Mug", Price = 9 }, new Product { Name = "Lamp", Price = 40 }); db.SaveChanges(); }
}

app.Run();
```

`appsettings.json`, with the people who approve:

<!-- snippet: samples/Examples/TwoPersonApproval/appsettings.json -->
```json
{
  "ConnectionStrings": { "Shop": "Data Source=shop.db" },
  "Vetoable": { "Approvers": ["marcus", "nora", "jordan"] }
}
```

Run it from a clone of the repository:

```bash
cd samples/Examples/TwoPersonApproval
dotnet run -- --environment Development --urls http://localhost:5178
```

The `#` lines under a command show what it answers; `...` stands for the parts left out. A line such as
`ID=<the "id" in the answer above>` is yours to fill in: put the value from that answer in place of the angle brackets.
The commands are written for bash or zsh (on Windows: Git Bash or WSL). The Windows Command Prompt and PowerShell read a
body in single quotes and a name such as `$ID` differently; the [README](../../README.md#your-first-approved-change-about-10-minutes) shows the form that works there (the body in a
file, `curl.exe`).

In a second terminal, Priya (the maker) asks for a new price:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"catalog.price","arguments":{"productId":1,"price":12}}'
# {"id":"<id>","action":"catalog.price","status":"Pending","author":"priya","initiator":"Human","requiredApprovals":2,"approvals":0, ...
# ... "text":"It moves money, so it needs 2 approvals." ... "approverNames":["jordan","marcus","nora"] ...
ID=<the "id" in the answer above>
```

She cannot approve it herself, and Sam, who is not on the list, does not even see it:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: priya" -H "X-Vetoable-Request: 1"
# {"title":"Forbidden","status":403,"detail":"The author may not decide on own ChangeSet.", ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: sam" -H "X-Vetoable-Request: 1"
# ... "status":404,"detail":"There is no such change, or you may not see it." ...
```

Marcus approves. One approval is not enough, and a second one from Marcus does not count:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":"Pending" ... "approvals":1 ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":9.0},{"id":2,"name":"Lamp","price":40.0}]
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":422,"detail":"marcus has already decided on <id>." ...
```

Nora is the second person. Her approval applies the change:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: nora" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ... "approvals":2 ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":12.0},{"id":2,"name":"Lamp","price":40.0}]
```

The same people can do all of it in a browser: `http://localhost:5178/trial/marcus` signs Marcus in and opens the console
at `/vetoable`, where the card shows the price before and after and an **Approve** button.

An approver can be a maker too. Marcus asks to remove the Lamp; the action says two approvals, and one rejection ends it:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: marcus" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"catalog.remove","arguments":{"productId":2}}'
# ... "action":"catalog.remove","status":"Pending","author":"marcus" ... "requiredApprovals":2 ... "kind":"Deleted" ...
# ... "text":"This action needs 2 approvals: its code says so." ... "approverNames":["jordan","nora"] ...
ASK=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/changesets/$ASK/reject -H "X-Trial-User: nora" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"reason":"We still sell it"}'
# ... "status":"Rejected" ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":12.0},{"id":2,"name":"Lamp","price":40.0}]
```

## How many, and who

- **How many.** The strictest of three wins: the action's category (`Money` and `DecisionAboutPerson`: two), the number the
  action declares (`[RequiresApproval(n)]`, or `requiresApproval` in
  [`vetoable.json`](../reference/vetoable-json.md#actions)), and your own `IApprovalPolicy` if you register one, which can
  look at the arguments and the diff. It is never less than one.
- **Who.** `Vetoable:Approvers` is the simple start. For roles, groups, Microsoft Entra ID or "refunds over $500 only
  Finance", answer the question "may this person approve this change?" from your app:
  [Who can do what](../who-can-do-what.md).
- **When it is applied.** On the last approval, at once. With `AutoApplyOnFinalApproval = false` in the options the
  suggestion stays approved until someone who may approve it presses Apply.

## Limits

- **Two approvals are two ids, not two proven humans.** People are told apart by the id your sign-in gives, compared byte
  for byte. If your identity provider can hand one person two spellings of an id, that person can approve their own
  suggestion. Give Vetoable one canonical id per person ([Limits](../limits.md#approvals-and-apply)).
- **An approval cannot be taken back.** With auto-apply on, the last approval applies at once
  ([Limits](../limits.md#approvals-and-apply)).
- **Rights are asked again at apply.** If the asker or an approver lost the right in the meantime, nothing is applied and
  the suggestion ends as Failed.
- **If the data moved while it waited**, the suggestion ends out of date and nothing is applied. Someone asks again.
- **A suggestion waits seven days by default**, then expires. Expiring on its own needs `AddVetoableBackground`; without
  it a suggestion past its time is marked expired when someone next tries to decide on it.
- **Only suggestions are checked.** A page of your app that calls `SaveChanges` itself is not under maker-checker. Route the
  changes that need it through an action.
- Vetoable works with EF Core 10 or 11 on .NET 10 or later and is a preview, not for production yet ([README](../../README.md)).
