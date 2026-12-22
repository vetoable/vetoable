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
    [AgentAction("catalog.rename", Label = "Rename")]
    public async Task Rename(int productId, string name, CancellationToken ct = default)
    {
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Name = name;
        await db.SaveChangesAsync(ct);
    }
}
