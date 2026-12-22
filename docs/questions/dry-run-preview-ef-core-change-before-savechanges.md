# Dry run / preview an EF Core change before SaveChanges is committed

<!-- example: samples/Examples/DryRun -->

**Short answer.** Put the change in a method, mark it `[AgentAction]`, and ask Vetoable for a preview:
`ChangeSetService.PreviewAsync` runs the method for real, `SaveChanges` included, inside a database transaction that is
rolled back, and returns what it wrote: each row, each field, the value before and after. Nothing is stored and the data is
as it was.

The same dry run is the first half of a suggestion. `POST /vetoable/changesets` (or an assistant's tool) runs it, stores
the result and waits for people; applying it later runs the method again and keeps the result only if it writes the same.

What you preview is a method, not a `DbContext` with pending changes. You cannot hand Vetoable a context you filled
yourself and ask what `SaveChanges` would do.

## A complete example

A shop with a method that discounts every product. It is the app in
[`samples/Examples/DryRun`](../../samples/Examples/DryRun), and CI runs it with the commands below. People are signed in by
the README's trial sign-in (`TrialSignIn.cs`, [README](../../README.md), Development only): whoever names themselves in the
header `X-Trial-User` is that person. A real app uses its own sign-in.

`Shop.cs`, the `DbContext` and the method:

<!-- snippet: samples/Examples/DryRun/Shop.cs -->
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

/// <summary>Your own business code: one method that changes many rows and calls SaveChanges itself.</summary>
public sealed class CatalogService(ShopContext db)
{
    [AgentAction("catalog.discount", Label = "Discount", Category = ActionCategory.Money)]
    public async Task Discount(decimal percent, CancellationToken ct = default)
    {
        if (percent is <= 0 or > 50) throw new BusinessRuleException("A discount is more than 0 and at most 50 percent.");
        foreach (var product in await db.Products.ToListAsync(ct))
            product.Price = Math.Round(product.Price * (100 - percent) / 100, 2);
        await db.SaveChangesAsync(ct);
    }
}
```

`Program.cs`, the whole file. The route `/preview/discount` is the preview:

<!-- snippet: samples/Examples/DryRun/Program.cs -->
```csharp
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Vetoable;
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

// The preview: run CatalogService.Discount for real, inside a transaction that is rolled back, and answer what it wrote.
// Nothing is stored: no suggestion, no audit entry, no change to the data.
app.MapGet("/preview/discount", async (decimal percent, HttpContext http, ActionRegistry actions, ChangeSetService vetoable, CancellationToken ct) =>
{
    if (VetoablePackageHttp.Person(http) is not { } me) return Results.Unauthorized();   // the preview runs with this person's rights
    try
    {
        var diff = await vetoable.PreviewAsync(actions.Call("catalog.discount", new { percent }), me, ct);
        return Results.Json(diff.Changes.Select(c => new { c.Entity, c.Key, c.DisplayName, Fields = c.Fields.Select(f => new { f.Field, f.Before, f.After }) }));
    }
    catch (Exception refused) when (refused is BusinessRuleException or VetoableException)   // your rule, or one of Vetoable's refusals
    {
        return Results.Problem(refused.Message, statusCode: 422);
    }
});

app.MapGet("/products", (ShopContext db) => db.Products.AsNoTracking().ToListAsync());   // the app's own page: what is in the database now

using (var scope = app.Services.CreateScope())   // makes the tables and two products, once
{
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
    db.Database.EnsureCreated();
    if (!db.Products.Any()) { db.Products.AddRange(new Product { Name = "Mug", Price = 9 }, new Product { Name = "Lamp", Price = 40 }); db.SaveChanges(); }
}

app.Run();
```

`appsettings.json`:

<!-- snippet: samples/Examples/DryRun/appsettings.json -->
```json
{
  "ConnectionStrings": { "Shop": "Data Source=shop.db" },
  "Vetoable": { "Approvers": ["marcus", "nora", "jordan"] }
}
```

Run it from a clone of the repository:

```bash
cd samples/Examples/DryRun
dotnet run -- --environment Development --urls http://localhost:5178
```

The `#` lines under a command show what it answers; `...` stands for the parts left out. A line such as
`ID=<the "id" in the answer above>` is yours to fill in: put the value from that answer in place of the angle brackets.
The commands are written for bash or zsh (on Windows: Git Bash or WSL). The Windows Command Prompt and PowerShell read a
body in single quotes and a name such as `$ID` differently; the [README](../../README.md#your-first-approved-change-about-10-minutes) shows the form that works there (the body in a
file, `curl.exe`).

In a second terminal, preview a 10 percent discount as Priya, then look at the data:

```bash
curl -s "http://localhost:5178/preview/discount?percent=10" -H "X-Trial-User: priya"
# [{"entity":"Product","key":"1","displayName":"Mug","fields":[{"field":"Price","before":"9","after":"8.1"}]},{"entity":"Product","key":"2","displayName":"Lamp","fields":[{"field":"Price","before":"40","after":"36"}]}]
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":9.0},{"id":2,"name":"Lamp","price":40.0}]
curl -s http://localhost:5178/vetoable/changesets -H "X-Trial-User: marcus"
# {"items":[],"next":null}
```

The method ran and saved, the preview shows both rows, the prices are still 9 and 40, and no suggestion was stored.

The method's own rule runs in the preview too:

```bash
curl -s "http://localhost:5178/preview/discount?percent=80" -H "X-Trial-User: priya"
# ... "status":422,"detail":"A discount is more than 0 and at most 50 percent."}
```

To turn the same change into a suggestion that people approve, ask for it through the API. It is the same dry run, stored:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"catalog.discount","arguments":{"percent":10}}'
# ... "status":"Pending" ... "requiredApprovals":2 ... "before":"9","after":"8.1" ... "before":"40","after":"36" ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":9.0},{"id":2,"name":"Lamp","price":40.0}]
```

## Limits

- The method really runs. The rollback takes back the rows it wrote through its `DbContext`; it does not take back an
  email, a call to another service, a queued job or a file. Network connections are stopped; the rest is yours to move out
  of the method: [Actions that send email, call another service or enqueue background jobs](../recipes/side-effects.md).
- Inside a run only `SaveChanges`, LINQ queries and key generation of the run's own `DbContext` reach the database. Raw SQL,
  `ExecuteUpdate`, `ExecuteDelete`, Dapper and a second `DbContext` are refused, so a method built on them cannot be
  previewed ([Limits](../limits.md#the-command-guard)).
- The method must not open a transaction of its own: Vetoable owns the one it runs in
  ([Recipe: keep your outbox](../recipes/app-outbox.md) shows how to join it).
- Some shapes cannot be shown, and a method that writes one is refused in the dry run: a collection of owned rows
  (`OwnsMany`), an owned or complex type in a JSON column
  ([Limits](../limits.md#owned-types-and-shapes-vetoable-cannot-show)).
- A preview is the data as it is now. Nothing is reserved: if the data moves before a suggestion is applied, the suggestion
  ends out of date and nothing is applied.
- A value that is new on every run (`Guid.NewGuid()`, `DateTime.UtcNow` written into a row) makes the dry run and the
  apply differ. Take such values from `IVetoableValues`, or declare the field
  ([Limits](../limits.md#interceptors-and-entities-that-stamp-time-or-user)).
- `PreviewAsync` checks the same rights as a suggestion: the person must be allowed to ask for the action.
- Vetoable works with EF Core 10 or 11 on .NET 10 or later and is a preview, not for production yet ([README](../../README.md)).
