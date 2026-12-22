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
