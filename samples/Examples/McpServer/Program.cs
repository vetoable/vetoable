using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Vetoable.AspNetCore;
using Vetoable.Mcp;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")));

builder.Services.AddScoped<CatalogService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<CatalogService>());
builder.Services.AddAuthorization(o => o.AddPolicy("vetoable:staff", p => p.RequireRole("staff")));

// snippet: mcp-services
// The MCP server: tools that read, and one tool per action that only suggests. There is no tool that approves or applies.
// UseTokenIdentity: the agent acts for the person signed in on the request, with that person's rights.
builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithVetoableTools(o => o.UseTokenIdentity());
// end snippet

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
// snippet: mcp-map
app.MapMcp("/mcp").RequireAuthorization();   // the agent's door: only signed-in callers
// end snippet
app.MapVetoable();          // the API, under /vetoable/
app.MapVetoableConsole();   // the page people use to approve: /vetoable

using (var scope = app.Services.CreateScope())   // makes the tables and two products, once
{
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
    db.Database.EnsureCreated();
    if (!db.Products.Any()) { db.Products.AddRange(new Product { Name = "Mug", Price = 9 }, new Product { Name = "Lamp", Price = 40 }); db.SaveChanges(); }
}

app.Run();
