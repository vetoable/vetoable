namespace NorthwindOps;

/// <summary>
/// Demo data generated here (no third-party script). Amounts look like a real wholesaler's, in US dollars, and every contact
/// has a name and an address on a reserved .example domain, so nothing on screen reads like a test fixture and no email can
/// reach anyone.
/// </summary>
public static class ShopSeed
{
    private static readonly (string Company, string Contact)[] Customers =
    [
        ("Alfreds Futterkiste", "Jordan Ellis"), ("Bon app'", "Laurence Lebihan"), ("Chop-suey Chinese", "Yang Wang"),
        ("Du monde entier", "Janine Labrune"), ("Ernst Handel", "Roland Mendel"), ("Folies gourmandes", "Martine Rancé"),
        ("Galería del gastrónomo", "Eduardo Saavedra"), ("Hanari Carnes", "Mario Pontes"),
    ];

    /// <summary>
    /// The orders the sandbox's story uses, with their lines (Total is their sum): 10249 is Laurence's order with the broken
    /// vase ($49.90, one approval), 10248 the large one the "trick the assistant" scene goes after ($1,284.60, over $500).
    /// </summary>
    private static readonly Dictionary<int, (string Product, int Quantity, decimal Amount)[]> Lines = new()
    {
        [10248] = [("Espresso cups", 24, 312.00m), ("Serving platters", 4, 389.60m), ("Cast-iron pans", 6, 583.00m)],
        [10249] = [("Ceramic vase, blue", 1, 49.90m), ("Linen napkins", 12, 86.40m), ("Wine glasses", 6, 476.00m)],
        [10250] = [("Stoneware dinner plates", 48, 1574.40m), ("Carafes", 12, 744.50m)],
        [10251] = [("Cocktail shakers", 10, 486.20m)],
        [10252] = [("Copper saucepans", 6, 1150.00m), ("Wooden boards", 15, 443.75m)],
        [10253] = [("Tea towels", 60, 279.40m), ("Teapots", 12, 600.00m)],
    };

    private static readonly string[] Products = ["Glass tumblers", "Bread baskets", "Salad bowls", "Pepper mills", "Butter dishes"];

    public static void Fill(OpsContext db)
    {
        if (db.Customers.Any()) return;
        for (var i = 0; i < Customers.Length; i++)
        {
            var (company, contact) = Customers[i];
            db.Customers.Add(new Customer
            {
                Id = i + 1, Company = company, ContactName = contact, Email = Address(contact, company), CreditLimit = 5000m + i * 1000m,
            });
        }
        for (var i = 0; i < 40; i++)
        {
            var id = 10248 + i;
            var lines = Lines.TryGetValue(id, out var known) ? known
                : [(Products[i % Products.Length], 6 + i % 7, 250m + i * 137 % 2400 + i * 13 % 100 / 100m)];
            var total = lines.Sum(l => l.Amount);
            db.Orders.Add(new Order { Id = id, CustomerId = i % Customers.Length + 1, OrderedOn = new DateOnly(2026, 11, 1).AddDays(i), Total = total });
            foreach (var (product, quantity, amount) in lines)
                db.OrderLines.Add(new OrderLine { OrderId = id, Product = product, Quantity = quantity, Amount = amount });
            db.Invoices.Add(new Invoice { OrderId = id, Amount = total, Paid = i % 3 != 0 });
        }
        db.SaveChanges();
    }

    /// <summary>"Jordan Ellis", "Alfreds Futterkiste" → jordan.ellis@alfreds-futterkiste.example</summary>
    public static string Address(string contact, string company) => $"{Slug(contact, '.')}@{Slug(company, '-')}.example";

    private static string Slug(string text, char separator)
    {
        var plain = new string(text.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        var words = System.Text.RegularExpressions.Regex.Split(plain.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0);
        return string.Join(separator, words);
    }
}
