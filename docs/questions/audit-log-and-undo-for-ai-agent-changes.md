# Audit log and undo for changes made by an AI agent

<!-- example: samples/Examples/AuditAndTakeBack -->

**Short answer.** With Vetoable every change an assistant or a person asks for is a *suggestion*, and every step of it
(asked, approved, rejected, applied, taken back) is one entry in a log, written in the same database transaction as the
step. Each entry holds who did it and when, and is chained to the entry before it by a hash, so a later edit of the log
shows. The values that changed (record, field, before, after) are kept with the suggestion.

Vetoable calls this **take back**. Taking an applied change back does not rewrite history: it makes a new
suggestion that puts the old values back, people approve it like any other, and both stay in the log.

## A complete example

A shop where a product is renamed, the log is read and checked, and the change is taken back. It is the app in
[`samples/Examples/AuditAndTakeBack`](../../samples/Examples/AuditAndTakeBack), and CI runs it with the commands below. The
suggestion is made by a person over the API here; one made by an assistant goes the same way, and its entries name both
("priya via agent:assistant"). People are signed in by the README's trial sign-in (`TrialSignIn.cs`,
[README](../../README.md), Development only): whoever names themselves in the header `X-Trial-User` is that person. A real
app uses its own sign-in.

`Shop.cs`, the `DbContext` and the action:

<!-- snippet: samples/Examples/AuditAndTakeBack/Shop.cs -->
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
    [AgentAction("catalog.rename", Label = "Rename")]
    public async Task Rename(int productId, string name, CancellationToken ct = default)
    {
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Name = name;
        await db.SaveChangesAsync(ct);
    }
}
```

`Program.cs`, the whole file. Nothing in it is about the log or about taking back: both come with `AddVetoable` and
`MapVetoable`:

<!-- snippet: samples/Examples/AuditAndTakeBack/Program.cs -->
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
app.MapVetoable();          // the API, under /vetoable/: suggestions, the audit log, take back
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

`appsettings.json`: Marcus and Nora approve, Jordan may read the whole log:

<!-- snippet: samples/Examples/AuditAndTakeBack/appsettings.json -->
```json
{
  "ConnectionStrings": { "Shop": "Data Source=shop.db" },
  "Vetoable": {
    "Approvers": ["marcus", "nora"],
    "Auditors": ["jordan"]
  }
}
```

Run it from a clone of the repository:

```bash
cd samples/Examples/AuditAndTakeBack
dotnet run -- --environment Development --urls http://localhost:5178
```

The `#` lines under a command show what it answers; `...` stands for the parts left out. A line such as
`ID=<the "id" in the answer above>` is yours to fill in: put the value from that answer in place of the angle brackets.
The commands are written for bash or zsh (on Windows: Git Bash or WSL). The Windows Command Prompt and PowerShell read a
body in single quotes and a name such as `$ID` differently; the [README](../../README.md#your-first-approved-change-about-10-minutes) shows the form that works there (the body in a
file, `curl.exe`).

In a second terminal, Priya asks for a new name and Marcus approves it:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"catalog.rename","arguments":{"productId":1,"name":"Big mug"}}'
# {"id":"<id>","action":"catalog.rename","status":"Pending","author":"priya", ...
ID=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Big mug","price":9.0},{"id":2,"name":"Lamp","price":40.0}]
```

**The log of one change.** Anyone who may see a suggestion reads its entries. What changed, with the values, is in the
history of the record:

```bash
curl -s "http://localhost:5178/vetoable/audit?changeSet=$ID" -H "X-Trial-User: marcus"
# {"items":[{"seq":1, ... "event":"Proposed","actor":"priya", ... {"seq":2, ... "event":"Approved","actor":"marcus", ... {"seq":3, ... "event":"Applied","actor":"marcus", ...
curl -s "http://localhost:5178/vetoable/records/Product/history?key=1" -H "X-Trial-User: marcus"
# {"items":[{"change":{"id":"<id>","action":"catalog.rename","status":"Applied","author":"priya", ... "field":"Name","before":"Mug","after":"Big mug" ...
```

**The whole log, its check and its export** are for the people in `Vetoable:Auditors` (or your own answer to
`CanReadAuditAsync`). Marcus is not one of them; Jordan is:

```bash
curl -s http://localhost:5178/vetoable/audit -H "X-Trial-User: marcus"
# {"title":"Forbidden","status":403,"detail":"Only an auditor reads the audit log beyond one change you may see.", ...
curl -s http://localhost:5178/vetoable/audit/verify -H "X-Trial-User: jordan"
# {"intact":true,"checked":3,"firstBroken":null,"problems":[],"entries":[]}
```

**Take it back.** Only someone who may approve the change may take it back. That makes a new suggestion with the old
values, and its asker cannot approve it:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/revert -H "X-Trial-User: priya" -H "X-Vetoable-Request: 1"
# {"title":"Forbidden","status":403,"detail":"priya may not take back <id>.", ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/revert -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# {"id":"<id>","action":"vetoable.revert","status":"Pending","author":"marcus", ... "field":"Name","before":"Big mug","after":"Mug" ... "revertOf":"<id>" ...
BACK=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/changesets/$BACK/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# {"title":"Forbidden","status":403,"detail":"The author may not decide on own ChangeSet.", ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$BACK/approve -H "X-Trial-User: nora" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":9.0},{"id":2,"name":"Lamp","price":40.0}]
curl -s http://localhost:5178/vetoable/changesets/$ID -H "X-Trial-User: marcus"
# ... "action":"catalog.rename","status":"Reverted" ...
```

The export is one JSON line per entry, oldest first, and a last line with the server's own check of all of it. Keep it
somewhere the database's administrators cannot write:

```bash
curl -s http://localhost:5178/vetoable/audit/export -H "X-Trial-User: jordan"
# {"seq":1, ... "event":"Proposed","actor":"priya", ... "event":"RevertProposed","actor":"marcus", ... "event":"Reverted","actor":"nora", ...
# {"verify":{"intact":true,"checked":8,"firstBroken":null,"problems":[],"entries":[]},"upToSeq":8}
```

**A take back never overwrites a later edit.** Rename the Mug twice, then try to take the first rename back:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"catalog.rename","arguments":{"productId":1,"name":"Big mug"}}'
# ... "status":"Pending" ...
OLD=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/changesets/$OLD/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ...
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"catalog.rename","arguments":{"productId":1,"name":"Huge mug"}}'
# ... "status":"Pending" ...
NEW=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/changesets/$NEW/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$OLD/revert -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":422,"detail":"Product 1.Name was changed since; take it back by hand.", ...
```

## Limits

- **What the log proves.** A check finds a partial edit: an entry changed, removed or re-linked, the last entries cut off, a
  stored suggestion that is not the one its entries describe. It cannot find a consistent rewrite of the whole log by someone
  who can write to the database. Keep the export outside it and compare
  ([what verification does and does not catch](../limits.md#what-verification-does-and-does-not-catch)).
- **What the log covers.** Suggestions that went through Vetoable. A write your app makes on its own (a page that calls
  `SaveChanges` directly, a script, a database tool) is not a suggestion and has no entry.
- **What cannot be taken back automatically.** A change that planned effects (an email was sent), unless its action names
  another action that takes it back (`Undo`). A deleted row whose key the database makes, or one with owned parts kept in
  tables of their own. A change to a row of a link table without a class of its own. The card says so in words and offers no
  Take back ([Limits](../limits.md#row-scope-and-reading)).
- **A take back needs the same approvals as the change**, and its asker cannot give one. With one approval needed you need
  two people who may approve; with two, three.
- **Take back is for people.** An assistant has no tool for it.
- Vetoable works with EF Core 10 or 11 on .NET 10 or later and is a preview, not for production yet ([README](../../README.md)).
