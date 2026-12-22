using Microsoft.EntityFrameworkCore;
using QuickStart;
using Vetoable.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
// Your own AddDbContext line stays as it is; the README snippet starts after it.
// Your app already signs people in (cookies, Microsoft Entra ID, ...); Vetoable uses that sign-in.

builder.Services.AddDbContext<ShopContext>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("shop")));

// snippet: quick-start
builder.Services.AddScoped<CatalogService>();
builder.Services.AddVetoable<ShopContext>(v => v.AddActions<CatalogService>());
builder.Services.AddAuthorization(o => o.AddPolicy("vetoable:staff", p => p.RequireRole("staff")));

var app = builder.Build();
app.MapVetoable();          // the API, under /vetoable/
app.MapVetoableConsole();   // the page people use: /vetoable
// end snippet
app.Run();
