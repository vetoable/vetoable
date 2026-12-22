using System.Globalization;

namespace NorthwindOps;

/// <summary>How the shop writes amounts for people: US dollars, "$1,284.60", whatever the server's culture is.</summary>
public static class Money
{
    public static string Usd(decimal amount) =>
        (amount < 0 ? "-" : "") + Math.Abs(amount).ToString("$#,##0.00", CultureInfo.InvariantCulture);
}
