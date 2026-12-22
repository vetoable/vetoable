using Microsoft.EntityFrameworkCore;

namespace NorthwindOps;

// Order-to-cash for a small wholesaler. Plain EF Core: no Vetoable attributes, no Vetoable in OnModelCreating.
public sealed class Customer
{
    public int Id { get; set; }
    public string Company { get; set; } = "";
    public string ContactName { get; set; } = "";
    public string Email { get; set; } = "";
    public decimal CreditLimit { get; set; }
}

public sealed class Order
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateOnly OrderedOn { get; set; }
    public decimal Total { get; set; }
    /// <summary>
    /// Refunded on the order as a whole, not for one item. A refund for an item writes only that item's line, so refunds for
    /// different items never touch the same row and never make each other stale; the order's refunded total and its status are
    /// read from the lines (OrderRefunds), never stored here.
    /// </summary>
    public decimal RefundedOnOrder { get; set; }
    /// <summary>Where the goods are ("Shipped"). A refund does not write it: "Partly refunded" is read (OrderRefunds.Status).</summary>
    public string Status { get; set; } = "Shipped";
}

/// <summary>An order's refunded total and status, read from its lines and its refunds on the order as a whole.</summary>
public static class OrderRefunds
{
    public static decimal Refunded(Order order, IEnumerable<OrderLine> lines) => order.RefundedOnOrder + lines.Sum(l => l.Refunded);

    public static string Status(Order order, decimal refunded) =>
        refunded <= 0 ? order.Status : refunded >= order.Total ? "Refunded" : "Partly refunded";

    /// <summary>Refunded and status of every order (or one), read together (SQLite cannot sum decimals, so on the client).</summary>
    public static async Task<Dictionary<int, (decimal Refunded, string Status)>> ReadAllAsync(OpsContext db, CancellationToken ct, int? orderId = null)
    {
        var orders = await db.Orders.AsNoTracking().Where(o => orderId == null || o.Id == orderId).ToListAsync(ct);
        var lines = (await db.OrderLines.AsNoTracking().Where(l => orderId == null || l.OrderId == orderId).Select(l => new { l.OrderId, l.Refunded }).ToListAsync(ct))
            .ToLookup(l => l.OrderId, l => l.Refunded);
        return orders.ToDictionary(o => o.Id, o =>
        {
            var refunded = o.RefundedOnOrder + lines[o.Id].Sum();
            return (refunded, Status(o, refunded));
        });
    }

    public static async Task<(decimal Refunded, string Status)> ReadAsync(OpsContext db, int orderId, CancellationToken ct) =>
        (await ReadAllAsync(db, ct, orderId)).TryGetValue(orderId, out var r) ? r : (0m, "");
}

/// <summary>One product line of an order; an order's Total is the sum of its lines.</summary>
public sealed class OrderLine
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public string Product { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Refunded for this item: its refunds together never more than Amount (RefundService).</summary>
    public decimal Refunded { get; set; }
}

public sealed class Invoice
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public decimal Amount { get; set; }
    public bool Paid { get; set; }
}

public sealed class Refund
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    /// <summary>The order line refunded, when the refund is for one item (null: an amount on the order as a whole).</summary>
    public int? OrderLineId { get; set; }
    public decimal Amount { get; set; }
    public string Reason { get; set; } = "";
}

/// <summary>What a customer wrote about an order. Filing it is the app's own code; it also starts the agent (a domain event).</summary>
public sealed class Complaint
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    /// <summary>The order line the customer names, if any.</summary>
    public int? OrderLineId { get; set; }
    /// <summary>The refund asked for; 0 for a question that asks for no money.</summary>
    public decimal AskedRefund { get; set; }
    public string Text { get; set; } = "";
}

public sealed class OpsContext(DbContextOptions<OpsContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<Complaint> Complaints => Set<Complaint>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Customer>().Property(c => c.Id).ValueGeneratedNever();
        b.Entity<Order>().Property(o => o.Id).ValueGeneratedNever();
        b.Entity<OrderLine>().HasOne<Order>().WithMany().HasForeignKey(l => l.OrderId);
        foreach (var p in b.Model.GetEntityTypes().SelectMany(t => t.GetProperties()).Where(p => p.ClrType == typeof(decimal)))
            p.SetPrecision(18); // SQLite: decimals as text keep their value
    }

    /// <summary>Demo data (see ShopSeed): eight customers, forty orders with their lines, an invoice for each.</summary>
    public static void Seed(OpsContext db) => ShopSeed.Fill(db);
}
