using Microsoft.EntityFrameworkCore;
using Vetoable;

namespace QuickStart;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
}

/// <summary>The app's own users table: who is on the staff, and in which groups (docs/who-can-do-what.md).</summary>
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

// snippet: action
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
// end snippet
