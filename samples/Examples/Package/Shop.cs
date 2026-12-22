using Microsoft.EntityFrameworkCore;
using Vetoable;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Stock { get; set; }
}

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
}

/// <summary>Your own business code. The attribute makes the method something the assistant may suggest, never do.</summary>
public sealed class StockService(ShopContext db)
{
    [AgentAction("stock.add", Label = "Restock", Description = "Add units to the stock of a product")]
    public async Task Add(int productId, int quantity, CancellationToken ct = default)
    {
        if (quantity is < 1 or > 1000) throw new BusinessRuleException("A restock is 1 to 1000 units.");   // your rule: the assistant gets these words
        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        product.Stock += quantity;
        await db.SaveChangesAsync(ct);
    }
}
