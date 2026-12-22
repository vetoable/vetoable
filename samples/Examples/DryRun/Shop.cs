using Microsoft.EntityFrameworkCore;
using Vetoable;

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

/// <summary>Your own business code: one method that changes many rows and calls SaveChanges itself.</summary>
public sealed class CatalogService(ShopContext db)
{
    [AgentAction("catalog.discount", Label = "Discount", Category = ActionCategory.Money)]
    public async Task Discount(decimal percent, CancellationToken ct = default)
    {
        if (percent is <= 0 or > 50) throw new BusinessRuleException("A discount is more than 0 and at most 50 percent.");
        foreach (var product in await db.Products.ToListAsync(ct))
            product.Price = Math.Round(product.Price * (100 - percent) / 100, 2);
        await db.SaveChangesAsync(ct);
    }
}
