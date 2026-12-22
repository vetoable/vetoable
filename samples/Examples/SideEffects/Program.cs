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
