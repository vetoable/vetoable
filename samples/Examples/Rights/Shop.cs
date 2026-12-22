using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Vetoable;
using Vetoable.AspNetCore;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
}

/// <summary>The app's own users table: who is in which group.</summary>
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

/// <summary>A person's groups by id, read from the app's own table at every check.</summary>
public sealed class StaffDirectory(ShopContext db) : IVetoableUserDirectory
{
    public async Task<ClaimsPrincipal?> FindAsync(Principal subject, CancellationToken ct)
    {
        var groups = await db.StaffGroups.Where(g => g.UserId == subject.Id).Select(g => g.Group).ToListAsync(ct);
        if (groups.Count == 0) return null; // not staff, or removed: no rights at all
        var claims = groups.Select(g => new Claim(ClaimTypes.Role, g)).Append(new Claim("sub", subject.Id));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "shop"));
    }
}
