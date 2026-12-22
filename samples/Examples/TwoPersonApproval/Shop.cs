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

public sealed class CatalogService(ShopContext db)
{
    // Money: two approvals by default.
    [AgentAction("catalog.price", Label = "Price", Category = ActionCategory.Money)]
    public async Task ChangePrice(int productId, decimal price, string? reason = null, CancellationToken ct = default)
    {
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Price = price;
        await db.SaveChangesAsync(ct);
    }

    // Any other action: say how many people must approve.
    [AgentAction("catalog.remove", Label = "Remove from the catalog"), RequiresApproval(2)]
    public async Task Remove(int productId, CancellationToken ct = default)
    {
        db.Products.Remove(await db.Products.SingleAsync(p => p.Id == productId, ct));
        await db.SaveChangesAsync(ct);
    }
}
