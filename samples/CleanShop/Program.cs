using CleanShop;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("shop") ?? "Data Source=shop.db"));

var app = builder.Build();
app.MapGet("/orders", (ShopContext db) => db.Orders.ToListAsync());
app.Run();
