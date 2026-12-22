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
