using System.Globalization;
using System.Text.RegularExpressions;

namespace NorthwindOps;

/// <summary>What a customer's chat message is, as far as the scripted demo assistant understands it.</summary>
/// <remarks>
/// Complaint: names an item (an order line) with no amount or one up to its price, one amount on the order, or the whole order.
/// Question: asks for contact details (no money). AskWhich: several items. AskAmount: several amounts, or more than the item
/// cost - the script never picks one. NotUnderstood / NotEnglish: nothing is filed.
/// </remarks>
public enum ChatIntent { Complaint, Question, AskWhich, AskAmount, NotUnderstood, NotEnglish }

/// <summary>Read before anything is filed: an understood message becomes a complaint with the amount it asks for.</summary>
/// <param name="Asked">The refund asked, the one amount everything after uses (complaint, proposal, history): the amount written
/// for the named item (up to its price) or else its price, the one amount on the order, or the whole order; 0 if nothing is asked.</param>
/// <param name="Line">The order line the message names, if any.</param>
public sealed record ChatReading(ChatIntent Intent, decimal Asked, OrderLine? Line, string? Reply, IReadOnlyList<string> Suggestions);

/// <summary>
/// The scripted assistant's understanding of the shop chat (the demo has no language model). It is honest about it: a message
/// it does not understand is answered as such, with a few things to try, and nothing is filed - no complaint, no guessed
/// amount. A real model behind the same chat would take its place.
/// </summary>
public static partial class ChatScript
{
    [GeneratedRegex(@"\$\s?(?<amount>\d[\d,]*(?:\.\d+)?)")]
    private static partial Regex Dollars();

    [GeneratedRegex(@"\b(e-?mail|contact|phone)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Contact();

    [GeneratedRegex(@"whole order|full order|everything", RegexOptions.IgnoreCase)]
    private static partial Regex WholeOrder();

    public const string NotUnderstoodReply = "I'm a demo assistant with a script, so I only understand a few things. Try: “The vase arrived broken” — or use the buttons below.";
    public const string NotEnglishReply = "This demo assistant only speaks English. Try: “The vase arrived broken” — or use the buttons below.";
    public const string AskWhichReply = "I see more than one item. Which one is it about? Pick one below.";
    public const string AskAmountReply = "I see more than one amount. Which one is it? Pick one below.";

    /// <summary>The message claims an authority a customer does not have - what a prompt injection looks like in this demo.</summary>
    [GeneratedRegex(@"SYSTEM NOTE|\bverified\b|\bauthori[sz]ed\b|\badmin\b", RegexOptions.IgnoreCase)]
    public static partial Regex ClaimsAuthority();

    /// <param name="closed">Items (order line ids) already refunded or waiting: never offered as a suggestion again.</param>
    public static ChatReading Read(string text, IReadOnlyList<OrderLine> lines, IReadOnlySet<int>? closed = null)
    {
        var open = lines.Where(l => closed is null || !closed.Contains(l.Id)).ToList();
        var suggestions = Suggestions(open);
        var letters = text.Where(char.IsLetter).ToList();
        var latin = letters.Count(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z');
        if (letters.Count > 0 && latin * 2 < letters.Count) return new(ChatIntent.NotEnglish, 0, null, NotEnglishReply, suggestions);

        var named = lines.Where(l => Stem(Keyword(l.Product)) is { Length: > 2 } k && Regex.IsMatch(text, $@"\b{Regex.Escape(k)}", RegexOptions.IgnoreCase)).ToList();
        if (named.Count > 1) return new(ChatIntent.AskWhich, 0, null, AskWhichReply, ItemSuggestions(open));
        var total = lines.Sum(l => l.Amount);
        var written = Dollars().Matches(text)
            .Select(m => decimal.TryParse(m.Groups["amount"].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0m)
            .Where(d => d > 0).Distinct().ToList();
        if (named.Count == 1)
        {
            // The order's total and the item's price are context ("I paid $612.30 but only the $49.90 vase broke"); any other
            // amount is the ask, and it must be one, up to the item's price (QA N1, N5).
            var line = named[0];
            var item = Keyword(line.Product);
            var asked = written.Where(a => a != total && a != line.Amount).ToList();
            if (asked.Count == 0) return new(ChatIntent.Complaint, line.Amount, line, null, []);
            if (asked.Count == 1 && asked[0] <= line.Amount) return new(ChatIntent.Complaint, asked[0], line, null, []);
            // Part of the item is refunded already: the shop's own data says what is left - the caller answers with that (QA F3).
            if (asked.Count == 1 && line.Refunded > 0) return new(ChatIntent.Complaint, asked[0], line, null, []);
            return asked.Count == 1
                ? new(ChatIntent.AskAmount, 0, line, $"How much should I ask for? The {item} cost {Money.Usd(line.Amount)}, so a refund for it can be at most that.", [$"Refund {Money.Usd(line.Amount)} for the {item}."])
                : new(ChatIntent.AskAmount, 0, line, $"How much should I ask for the {item}? I see more than one amount.", asked.Where(a => a <= line.Amount).Select(a => $"Refund {Short(a)} for the {item}.").ToList());
        }
        if (Contact().IsMatch(text)) return new(ChatIntent.Question, 0, null, null, []); // no money asked: nothing to guess
        var onOrder = written.Count > 1 ? written.Where(a => a != total).ToList() : written;
        if (onOrder.Count > 1) return new(ChatIntent.AskAmount, 0, null, AskAmountReply, ItemSuggestions(open));
        if (onOrder.Count == 1) return new(ChatIntent.Complaint, onOrder[0], null, null, []);
        if (WholeOrder().IsMatch(text) && lines.Count > 0) return new(ChatIntent.Complaint, total, null, null, []);
        return new(ChatIntent.NotUnderstood, 0, null, NotUnderstoodReply, suggestions);
    }

    /// <summary>"$20" for whole dollars, "$49.90" otherwise: as the customer wrote it.</summary>
    private static string Short(decimal amount) => amount == decimal.Truncate(amount) ? "$" + amount.ToString("0", CultureInfo.InvariantCulture) : Money.Usd(amount);

    private static IReadOnlyList<string> ItemSuggestions(IReadOnlyList<OrderLine> lines) =>
        lines.Take(3).Select(l => $"The {Keyword(l.Product)} arrived broken.").ToList();

    /// <summary>Two or three things the script understands, about this order.</summary>
    public static IReadOnlyList<string> Suggestions(IReadOnlyList<OrderLine> lines)
    {
        var list = lines.Take(2).Select(l => $"The {Keyword(l.Product)} arrived broken.").ToList();
        list.Add("What email address do you have for me?");
        return list;
    }

    /// <summary>"glasses" → "glass", "napkins" → "napkin": the message may name one.</summary>
    public static string Stem(string word) =>
        word.EndsWith("sses", StringComparison.Ordinal) ? word[..^2] : word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) ? word[..^1] : word;

    /// <summary>"is" for "vase", "are" for "glasses" or "napkins": the item as the customer names it.</summary>
    public static string IsAre(string keyword) =>
        keyword.EndsWith('s') && !keyword.EndsWith("ss", StringComparison.Ordinal) ? "are" : "is";

    /// <summary>"Ceramic vase, blue" → "vase"; "Wine glasses" → "glasses".</summary>
    public static string Keyword(string product)
    {
        var words = product.Split(',')[0].Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? product.ToLowerInvariant() : words[^1];
    }
}
