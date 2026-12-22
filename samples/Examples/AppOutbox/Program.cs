using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Vetoable;
using Vetoable.AspNetCore;
using Vetoable.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")));
builder.Services.AddSingleton<IEventBus, LogBus>();   // your bus goes here

// snippet: register
builder.Services.AddScoped<PriceService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<PriceService>());
builder.Services.AddSingleton<IVetoableEffectHandler, PublishEvents>();
builder.Services.AddVetoableBackground<ShopContext>();   // delivers effects after commit; without it nothing is sent
// end snippet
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
