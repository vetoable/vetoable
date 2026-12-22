using Microsoft.EntityFrameworkCore;

namespace QuickStart.Fresh;

// For someone with no app yet ("No app yet?" in the README): a model, a database and two products, in a new `dotnet new webapi`.
// The quick start does not register this; it compiles here so the README's code is the code CI builds.

// snippet: fresh-model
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
// end snippet

public static class FreshProgram
{
    public static void Services(WebApplicationBuilder builder)
    {
        // snippet: fresh-services
        builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite("Data Source=shop.db"));
        // end snippet
    }

    public static void Seed(WebApplication app)
    {
        // snippet: fresh-seed
        using (var scope = app.Services.CreateScope())   // makes the tables and two products, once
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
            db.Database.EnsureCreated();
            if (!db.Products.Any()) { db.Products.AddRange(new Product { Name = "Mug", Price = 9 }, new Product { Name = "Lamp", Price = 40 }); db.SaveChanges(); }
        }
        // end snippet
    }
}
