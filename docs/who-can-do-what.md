# Who can do what

Vetoable has no users of its own. **Rights come from your app**: from the roles and groups your sign-in already knows
(Microsoft Entra ID, ASP.NET Core roles, your own users table), asked at the moment they are needed. Vetoable asks a
question; your app answers it.

The `Vetoable:Approvers` list in the configuration is only the simple start. Move to your app's own rights as soon as more
than a handful of people approve.

## The example: an eShop back office

| Person | Groups | What they do |
|---|---|---|
| Priya | Staff | Runs the catalog. Asks the assistant for changes ("Top up the GPS watch to 200"). |
| Marcus | Staff, Approvers, Pricing | Approves suggestions, prices included. |
| Nora | Staff, Approvers, Pricing, Finance | Approves suggestions, prices and refunds over $500 included. Reads sensitive fields. |
| Jordan | Staff, Auditors | Reads the whole log. Approves nothing. |

Priya asks for a new price. Marcus and Nora are both in Pricing, so the card waits in their Inbox under **Waiting for you**, and in Priya's under
**Asked by you**. A price is money, so it needs two approvals. Marcus approves; Nora approves, and the price is applied.
Priya's bell says so. Jordan finds it later in the log.

## Rights from your app

Vetoable asks these questions. Each one is a method of `IVetoableAuthorizer`:

| Question | Method | Used for |
|---|---|---|
| May this person ask for this change? | `CanProposeAsync` | asking, directly or through the assistant |
| May this person see this kind of record? | `CanReadAsync` | what people and the assistant may read |
| **May this person approve this change?** | `CanApproveAsync` | Approve and Reject; the card's "Waiting for you" |
| May this person read this sensitive field? | `CanReadSensitiveAsync` | `***` or the value |
| May this person read the whole log? | `CanReadAuditAsync` | the whole log, its check and export (Admin) |
| May this person see every assistant run? | `CanViewAgentRunsAsync` | Assistant activity (Admin) |
| May this person see how the assistant is doing? | `CanViewReviewRecordAsync` | How the assistant is doing (Admin) |
| May this person administer Vetoable? | `CanAdministerAsync` | What the assistant sees (Admin) |

The last five are closed by default: nobody, until you say who. They are only ever open to a person acting alone, never to
an assistant acting for them.

You answer them in one of two ways.

### 1. ASP.NET Core policies (roles, Microsoft Entra ID)

`AddVetoableAuthorization<TDirectory>()` maps each question to a policy you define with the usual `AddAuthorization`. The
most specific policy wins: `vetoable:approve:catalog.price` before `vetoable:approve`. A question without a policy is
answered "no".

<!-- snippet: samples/QuickStart/Rights.cs#roles -->
```csharp
services.AddVetoableAuthorization<StaffDirectory>();
services.AddSingleton<IAuthorizationHandler, RefundsOverHandler>();
services.AddAuthorization(o =>
{
    o.AddPolicy("vetoable:staff", p => p.RequireRole("Staff"));
    o.AddPolicy("vetoable:read", p => p.RequireRole("Staff"));
    o.AddPolicy("vetoable:propose", p => p.RequireRole("Staff"));
    o.AddPolicy("vetoable:approve", p => p.RequireRole("Approvers"));
    o.AddPolicy("vetoable:approve:catalog.price", p => p.RequireRole("Pricing"));
    o.AddPolicy("vetoable:approve:refunds.issue", p => p.AddRequirements(new RefundsOver(500m)));
    o.AddPolicy("vetoable:audit", p => p.RequireRole("Auditors"));
    o.AddPolicy("vetoable:settings", p => p.RequireRole("Owners"));
    o.AddPolicy("vetoable:sensitive", p => p.RequireRole("Finance"));
});
```

With Microsoft Entra ID, `RequireRole("Pricing")` reads the app roles in the person's token, as anywhere else in your app.

The resource of an approve policy is the `ChangeSet`, so a requirement handler can look at the arguments. Refunds up to
$500 need an approver; above that, only Finance:

<!-- snippet: samples/QuickStart/Rights.cs#refunds-over -->
```csharp
/// <summary>Refunds up to the limit: any approver. Above it: only Finance.</summary>
public sealed record RefundsOver(decimal Limit) : IAuthorizationRequirement;

public sealed class RefundsOverHandler : AuthorizationHandler<RefundsOver, ChangeSet>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RefundsOver requirement, ChangeSet change)
    {
        var amount = JsonDocument.Parse(change.Action.ArgumentsJson).RootElement.GetProperty("amount").GetDecimal();
        if (context.User.IsInRole("Finance") || (amount <= requirement.Limit && context.User.IsInRole("Approvers")))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
```

**The directory.** A change is often applied in someone else's request: the last approver's. Priya's token is not there.
So Vetoable asks your `IVetoableUserDirectory` for a person's claims by id, at every check. Read them from your users table,
or from Microsoft Graph (the person's app role assignments):

<!-- snippet: samples/QuickStart/Rights.cs#directory -->
```csharp
/// <summary>A person's roles by id, read from the app's own table at every check.</summary>
public sealed class StaffDirectory(ShopContext db) : IVetoableUserDirectory
{
    public async Task<ClaimsPrincipal?> FindAsync(Principal subject, CancellationToken ct)
    {
        var groups = await db.StaffGroups.Where(g => g.UserId == subject.Id).Select(g => g.Group).ToListAsync(ct);
        if (groups.Count == 0) return null; // not staff, or removed: no rights at all
        var claims = groups.Select(g => new Claim(ClaimTypes.Role, g)).Append(new Claim("sub", subject.Id));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "shop"));
    }
}
```

`CurrentRequestUserDirectory` knows only the person of the current request. It is for demos: an approval by someone else
then fails the re-check at apply.

### 2. Your own authorizer (your users table)

When your rules do not fit policies, implement `IVetoableAuthorizer` yourself. Here every question goes to the app's own
`StaffGroups` table:

<!-- snippet: samples/QuickStart/Rights.cs#authorizer -->
```csharp
/// <summary>Every right, asked of the app's own users table at the moment it is needed.</summary>
public sealed class ShopAuthorizer(IServiceScopeFactory scopes) : IVetoableAuthorizer
{
    public Task<bool> CanProposeAsync(Principal person, ActionCall action, CancellationToken ct) => InGroupAsync(person, "Staff", ct);
    public Task<bool> CanReadAsync(Principal person, string entity, CancellationToken ct) => InGroupAsync(person, "Staff", ct);

    // "May this person approve this change?"
    public async Task<bool> CanApproveAsync(Principal person, ChangeSet change, CancellationToken ct) => change.Action.ActionName switch
    {
        "catalog.price" => await InGroupAsync(person, "Pricing", ct),
        "refunds.issue" when Amount(change) > 500m => await InGroupAsync(person, "Finance", ct),
        _ => await InGroupAsync(person, "Approvers", ct),
    };

    // Closed by default; here by group, and only for a person acting alone (never an assistant for them).
    public Task<bool> CanReadAuditAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Auditors", ct);
    public Task<bool> CanViewAgentRunsAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Admins", ct);
    public Task<bool> CanViewReviewRecordAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Admins", ct);
    public Task<bool> CanAdministerAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Admins", ct);
    public Task<bool> CanViewSettingsAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Admins", ct);
    public Task<bool> CanReadSensitiveAsync(Principal person, string entity, string field, CancellationToken ct) =>
        AloneInGroupAsync(person, "Finance", ct);

    private static decimal Amount(ChangeSet change) =>
        JsonDocument.Parse(change.Action.ArgumentsJson).RootElement.GetProperty("amount").GetDecimal();

    private Task<bool> AloneInGroupAsync(Principal person, string group, CancellationToken ct) =>
        person.Kind == PrincipalKind.Human && person.Actor is null ? InGroupAsync(person, group, ct) : Task.FromResult(false);

    private async Task<bool> InGroupAsync(Principal person, string group, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
        return await db.StaffGroups.AnyAsync(g => g.UserId == person.Id && g.Group == group, ct);
    }
}
```

<!-- snippet: samples/QuickStart/Rights.cs#authorizer-register -->
```csharp
services.AddSingleton<IVetoableAuthorizer, ShopAuthorizer>();
```

The authorizer is a singleton: open a scope for your `DbContext`, as above.

**Assistants need a profile.** With your own authorizer (either way above), an assistant may do only what its profile in
`vetoable.json` allows (`agents`, see the [reference](reference/vetoable-json.md#agents)). It always acts with the rights of
the person it works for, never more.

### Changes in your identity system take effect at once

Vetoable keeps no copy of your groups. Remove Marcus from Pricing in Entra ID or in your table, and the prices leave his
Inbox at his next request. Add him back, and they return. No configuration, no restart.

Rights are checked again when a change is applied. If the asker or an approver lost the right in the meantime, nothing is
applied and the suggestion ends as Failed, with the reason.

### The simple start: `Vetoable:Approvers`

Without an authorizer of your own, Vetoable uses lists in the configuration (user ids):

```json
{
  "Vetoable": {
    "Approvers": ["marcus", "nora"],
    "Auditors": ["jordan"],
    "SensitiveReaders": ["nora"],
    "AgentOperators": [],
    "ReviewRecordViewers": [],
    "SettingsViewers": [],
    "Admins": []
  }
}
```

- Any signed-in staff member may read and ask. Only the people in `Approvers` approve.
- The lists are read at startup: a change needs a restart.
- With a list, a card can name who may still approve ("Marcus, Nora"). With your own rights it cannot list a group, so it
  says "1 more approval needed".
- Without `Approvers`, nothing can be approved, and Vetoable says so at startup.

A user id is the `sub` claim, else the name identifier claim (what ASP.NET Core Identity, cookie sign-ins and an OIDC `sub` mapped by
the framework carry), else the user name (`User.Identity.Name`); each is trimmed, and one that is only white space counts as empty. The same
id is used by the API, MCP and the windows. **For Identity and cookie apps the id is the name identifier (a GUID), not the user name or the
email.** Config lists such as `Vetoable:Approvers` and `Vetoable:Auditors` must hold those ids. A development database whose suggestions were
made under the old id (the user name) should be recreated: the author would otherwise read as another person.

## Who is staff

The `vetoable:staff` policy says who is staff. Every Vetoable endpoint, the MCP tools and every right require it. A shopper
who signs in to the same site gets nothing: no Inbox, no assistant, no right. You can also mark customers with the claim
`vetoable_kind=customer`. Without the policy, any signed-in user counts as staff, and Vetoable warns at startup.

## Who can open `/vetoable`

`MapVetoableConsole()` is closed by default. Until you say who, it opens only for a developer on their own machine: the
Development environment, a request to `localhost`, no proxy in between. Everyone else gets a page that says how to open it.

It opens to others when you:

- define the `vetoable:staff` policy: then it needs a signed-in person who meets it; or
- set `o.Authorization = "SomePolicy"` or `o.AuthorizeWith = http => ...` in `MapVetoableConsole(configure: o => ...)`.

`o.AllowAnonymous = true` opens the page, not the data, and Vetoable warns at startup. Every window still reads through the
API with the person's own rights.

## Who sees what

A person sees a suggestion when they asked for it (also through the assistant) or when they may approve it. Nobody else
sees it, not even its title. "May approve" includes the row scope: someone who has the right but whose row scope (`AddRowScope`)
leaves out any row the suggestion changes, deletes or creates cannot approve it, reject it, apply it or take it back, so for them it does not exist: not in a list,
a card, a record's history, the audit of that suggestion, the events, the questions or the reasons of the review record. A row
that does not exist yet is tested by running the scope on the proposed values (a scope the code cannot run on an unsaved row
hides it). For a multi-tenant host, declare the tenant as a row scope and a person of another tenant reads no suggestion of
yours; the rights that read everything on purpose are the exceptions, listed in [limits](limits.md#row-scope-and-reading). The one
who asked still sees their own suggestion, without the rows they no longer see.

| Section | Who | What |
|---|---|---|
| Inbox · **Waiting for you** | anyone who may approve | suggestions waiting for *their* decision; never their own |
| Inbox · **Asked by you** | the asker | their own suggestions and what happened to them |
| Inbox · **Done** | everyone | decided suggestions they may see, newest first |
| **Assistant** | staff, with the built-in assistant (`AddVetoableAgent`) | their own conversations only; nobody lists another person's, an admin included |
| **History** | everyone | the decided suggestions they may see, newest first |
| Admin · **Log integrity & export** | audit readers (`CanReadAuditAsync`) | the whole log, its check and export |
| Admin · **Assistant activity** | assistant operators (`CanViewAgentRunsAsync`) | every assistant run, for anyone |
| Admin · **How the assistant is doing** | review-record viewers (`CanViewReviewRecordAsync`) | per action: decided, right first time, taken back, redone by a person, and the reasons people gave for suggestions they may see |
| Admin · **What the assistant sees** | admins (`CanAdministerAsync`) | each assistant's profile and what it sees for a person |
| Admin · **Settings** | settings viewers (`CanViewSettingsAsync`) and admins | every setting in force, read-only: who approves, who sees what, the assistants' limits, the guards, what the startup checks found |

**Settings.** The right is `CanViewSettingsAsync`, closed by default and only for a person acting alone (never an assistant, never a
customer). With the built-in rights it is the list `Vetoable:SettingsViewers`; with `AddVetoableAuthorization` the policy
`vetoable:settings` decides when you define it, else the list. In both, **a person who may administer (`CanAdministerAsync`) may also
view the settings**. An authorizer of your own answers no until it implements the member. The page lists the ids on your access lists
and names your policies (never what a policy requires), so give the right to the people who own the system, not to every staff member.
It shows the settings; it changes none ([ADR 0030](adr/0030-settings-in-one-place.md)).

**How the assistant is doing.** The right shows the counts for every assistant and every action, whoever asked; it is a right
over the whole record, so give it to the people who own the assistant. Only the reasons people gave when they rejected are
scoped, one suggestion at a time: you read a reason only for a suggestion you asked for or may approve. The "right first
time" rate is strict on purpose: withdrawn, expired, out-of-date and failed suggestions count as decided, because a person's
time was spent on them. A person's own edit with a different action is not counted as "redone by a person".

A section shows only when it is mapped and the person may use it. Jordan sees Inbox, History and the log; Priya sees no
Admin at all.

An assistant operator sees what assistants read for anyone. Give that right narrowly, as you would read access to everyone's
mailbox.

## Masking

- **Sensitive fields** (`"sensitive": true` in `vetoable.json`, or `[Sensitive]`) read `***` for everyone who may not read
  them, in the diff, in what will be sent, and in the assistant's words. The assistant never gets the value.
- **Hidden** entities and fields are never shown to the assistant.
- When a suggestion goes out of date because of a record a person may not see, they read "a record you may not see changed",
  never its key or values.
- A record outside a person's row scope (`AddRowScope`) is not found for them.

## The asker never approves their own

Priya cannot approve what she asked for, directly or through the assistant. Neither can an assistant approve anything: only
people approve, and only people apply. This holds with any authorizer.

**Who may press Apply** ([ADR 0029](adr/0029-evidence-formats-version-2.md) §8): a person who may approve the suggestion, may
read every entity it changes and sees every row, the same as for approving. Priya may apply her own suggestion once others
have fully approved it: applying decides nothing. Her own approval never counts toward that.

**Self-approval is for demos on a developer's machine only.** `AllowSelfApprovalInDevelopment` works only when the app's
environment is `Development`; switched on anywhere else, the app stops at startup and says why. A decision made through it is
marked in the approval and in its audit entry, and the card says "self-approval in development" beside it.

**Ids are compared byte for byte.** People are told apart by the id your sign-in gives, compared exactly: `Priya` and
`priya` are two people. If your identity provider can vary the casing of an id, or hands out aliases, the same person can
approve their own suggestion under the other spelling. Give Vetoable one canonical id per person: normalise it where the
principal is made, before it reaches Vetoable.

**An approval cannot be taken back.** With auto-apply off, a mistake found after the last approval cannot be stopped by the
approvers: do not press Apply and let the suggestion expire, or take the change back once it is applied
([limits](limits.md#approvals-and-apply)).

## A complete example

<!-- example: samples/Examples/Rights -->

Rights from the app's own table, with ASP.NET Core policies. It is the app in
[`samples/Examples/Rights`](../samples/Examples/Rights), and CI runs it with the commands below. People are signed in by the
README's trial sign-in (`TrialSignIn.cs`, [README](../README.md), Development only): whoever names themselves in the header
`X-Trial-User` is that person, with the role `staff`. A real app uses its own sign-in.

| Person | Groups in the app's table |
|---|---|
| Priya | staff |
| Sam | staff, approvers |
| Marcus | staff, approvers, pricing |
| Nora | staff, approvers, pricing |
| Jordan | staff, auditors |

`Shop.cs`, the `DbContext` with the groups table, the action and the directory:

<!-- snippet: samples/Examples/Rights/Shop.cs -->
```csharp
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Vetoable;
using Vetoable.AspNetCore;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
}

/// <summary>The app's own users table: who is in which group.</summary>
public sealed class StaffGroup
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public string Group { get; set; } = "";
}

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<StaffGroup> StaffGroups => Set<StaffGroup>();
}

public sealed class CatalogService(ShopContext db)
{
    [AgentAction("catalog.price", Label = "Price", Category = ActionCategory.Money)]
    public async Task ChangePrice(int productId, decimal price, string? reason = null, CancellationToken ct = default)
    {
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Price = price;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>A person's groups by id, read from the app's own table at every check.</summary>
public sealed class StaffDirectory(ShopContext db) : IVetoableUserDirectory
{
    public async Task<ClaimsPrincipal?> FindAsync(Principal subject, CancellationToken ct)
    {
        var groups = await db.StaffGroups.Where(g => g.UserId == subject.Id).Select(g => g.Group).ToListAsync(ct);
        if (groups.Count == 0) return null; // not staff, or removed: no rights at all
        var claims = groups.Select(g => new Claim(ClaimTypes.Role, g)).Append(new Claim("sub", subject.Id));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "shop"));
    }
}
```

`Program.cs`, the whole file:

<!-- snippet: samples/Examples/Rights/Program.cs -->
```csharp
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Vetoable.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")));

builder.Services.AddScoped<CatalogService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<CatalogService>());

// Rights from the app: each question Vetoable asks is a policy, answered from the groups StaffDirectory reads.
builder.Services.AddVetoableAuthorization<StaffDirectory>();
builder.Services.AddAuthorization(o =>
{
    // Who is staff at all. Asked of the signed-in user of a request and of the claims the directory returns: both hold "staff".
    o.AddPolicy("vetoable:staff", p => p.RequireRole("staff"));
    o.AddPolicy("vetoable:read", p => p.RequireRole("staff"));
    o.AddPolicy("vetoable:propose", p => p.RequireRole("staff"));
    o.AddPolicy("vetoable:approve", p => p.RequireRole("approvers"));
    o.AddPolicy("vetoable:approve:catalog.price", p => p.RequireRole("pricing"));   // the most specific policy wins
    o.AddPolicy("vetoable:audit", p => p.RequireRole("auditors"));
});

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

using (var scope = app.Services.CreateScope())   // makes the tables, two products and the people of the page, once
{
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
    db.Database.EnsureCreated();
    if (!db.Products.Any())
    {
        db.Products.AddRange(new Product { Name = "Mug", Price = 9 }, new Product { Name = "Lamp", Price = 40 });
        (string User, string[] Groups)[] people =
        [
            ("priya", ["staff"]),
            ("sam", ["staff", "approvers"]),
            ("marcus", ["staff", "approvers", "pricing"]),
            ("nora", ["staff", "approvers", "pricing"]),
            ("jordan", ["staff", "auditors"]),
        ];
        foreach (var (user, groups) in people)
            db.StaffGroups.AddRange(groups.Select(g => new StaffGroup { UserId = user, Group = g }));
        db.SaveChanges();
    }
}

app.Run();
```

`appsettings.json` has no `Vetoable:Approvers` list: who approves comes from the table.

<!-- snippet: samples/Examples/Rights/appsettings.json -->
```json
{
  "ConnectionStrings": { "Shop": "Data Source=shop.db" }
}
```

The `vetoable:staff` policy is asked twice: of the signed-in user of the request, and of the claims your directory returns
for a person. Both must pass, so here the sign-in's role and the table's group have the same name, `staff`.

Run it from a clone of the repository:

```bash
cd samples/Examples/Rights
dotnet run -- --environment Development --urls http://localhost:5178
```

The `#` lines under a command show what it answers; `...` stands for the parts left out. A line such as
`ID=<the "id" in the answer above>` is yours to fill in: put the value from that answer in place of the angle brackets.
The commands are written for bash or zsh (on Windows: Git Bash or WSL). The Windows Command Prompt and PowerShell read a
body in single quotes and a name such as `$ID` differently; the [README](../README.md#your-first-approved-change-about-10-minutes) shows the form that works there (the body in a
file, `curl.exe`).

In a second terminal, Priya asks for a new price. Sam is an approver, but prices are for the people in `pricing`, so for him
the suggestion does not exist. Neither does it for Jordan, who approves nothing:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets -H "X-Trial-User: priya" -H "Content-Type: application/json" -H "X-Vetoable-Request: 1" -d '{"action":"catalog.price","arguments":{"productId":1,"price":12}}'
# {"id":"<id>","action":"catalog.price","status":"Pending","author":"priya","initiator":"Human","requiredApprovals":2,"approvals":0, ...
ID=<the "id" in the answer above>
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: sam" -H "X-Vetoable-Request: 1"
# ... "status":404,"detail":"There is no such change, or you may not see it." ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: jordan" -H "X-Vetoable-Request: 1"
# ... "status":404,"detail":"There is no such change, or you may not see it." ...
```

Marcus and Nora are in `pricing`. Their two approvals apply the price:

```bash
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: marcus" -H "X-Vetoable-Request: 1"
# ... "status":"Pending" ... "approvals":1 ...
curl -s -X POST http://localhost:5178/vetoable/changesets/$ID/approve -H "X-Trial-User: nora" -H "X-Vetoable-Request: 1"
# ... "status":"Applied" ... "approvals":2 ...
curl -s http://localhost:5178/products
# [{"id":1,"name":"Mug","price":12.0},{"id":2,"name":"Lamp","price":40.0}]
```

Jordan is in `auditors` and reads the whole log; Marcus is not:

```bash
curl -s http://localhost:5178/vetoable/audit -H "X-Trial-User: jordan"
# ... "event":"Proposed","actor":"priya" ... "event":"ApprovalAdded","actor":"marcus" ... "event":"Approved","actor":"nora" ... "event":"Applied","actor":"nora" ...
curl -s http://localhost:5178/vetoable/audit -H "X-Trial-User: marcus"
# {"title":"Forbidden","status":403,"detail":"Only an auditor reads the audit log beyond one change you may see.", ...
```
