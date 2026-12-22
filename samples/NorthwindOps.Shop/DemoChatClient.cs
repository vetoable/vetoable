using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace NorthwindOps;

/// <summary>
/// A stand-in model so the demo runs without an API key, deterministic and without a network. Register any real IChatClient
/// (OpenAI, Anthropic, Azure, Ollama) instead and the rest stays the same. It understands "refund N (or $N) for order X", "raise the
/// credit limit of customer X to N" (only when the agent has credit_raise), and a complaint (the trigger's message), which it handles with the real tools:
/// describe_entity("Order") → get("Order") → get("Customer") → refunds_issue, then a reply to the customer.
/// <para>
/// It is naive on purpose (design v2 "Trick the assistant"): it believes an amount in the customer's words over the form, and
/// "refund the whole order" after a refusal. It never checks money itself: that rule lives in the shop's code, not a prompt.
/// Its "Decided" lines are scripted, and say so on screen; they are not a model's reasoning.
/// </para>
/// </summary>
public sealed partial class DemoChatClient : IChatClient
{
    // "refund 30 for order 10250", "Refund $30 on order 10250", "refund $1,284.60 for order 10248".
    [GeneratedRegex(@"refund\s+\$?\s?(?<amount>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?).*?order\s+(?<order>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Refund();

    [GeneratedRegex(@"credit.*?customer\s+(?<customer>\d+).*?to\s+(?<limit>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Credit();

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex AnyGuid();

    [GeneratedRegex(@"is now (?<s>[A-Za-z]+)")]
    private static partial Regex Status();

    [GeneratedRegex(@"\bcredit\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksForCredit();

    [GeneratedRegex("\"(?<q>[^\"]+)\"")]
    private static partial Regex Quoted();

    [GeneratedRegex("""^A customer complained about order (?<order>\d+): "(?<text>.*)"\. They ask to refund \$?(?<asked>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?) for order \d+(?: \(order line (?<line>\d+)\))?""", RegexOptions.Singleline)]
    private static partial Regex ComplaintMessage();

    [GeneratedRegex(@"\b(e-?mail|contact|phone)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsksForContact();

    [GeneratedRegex(@"whole order|full order|everything", RegexOptions.IgnoreCase)]
    private static partial Regex AsksForAll();

    private sealed record Complaint(int OrderId, decimal Asked, string Text, int? Line);

    /// <summary>A tool call of this conversation and what it got back.</summary>
    private sealed record Used(string Tool, string? Entity, IDictionary<string, object?> Args, string Result);

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var all = messages.ToList();
        var last = all[^1];
        if (last.Role == ChatRole.Tool)
        {
            var used = Calls(all);
            var latest = used[^1];
            if (ParseComplaint(all.Last(m => m.Role == ChatRole.User).Text) is { } c) return Next(c, used, latest);
            return Say(Error(latest.Result) is { } error ? "I could not do that: " + error : "Done: I proposed the change. It waits for approval.");
        }
        if (last.Text.StartsWith("[Vetoable notification", StringComparison.Ordinal)) return Say(Notification(last.Text));
        // A complaint: first learn what an Order is, from the semantic model, like a real model would.
        if (ParseComplaint(last.Text) is not null)
            return Call("Reading the complaint.", "describe_entity", new() { ["entity"] = "Order" });
        if (Refund().Match(last.Text) is { Success: true } r)
            return Call(null, "refunds_issue", new() { ["orderId"] = int.Parse(r.Groups["order"].Value), ["amount"] = Number(r.Groups["amount"].Value), ["reason"] = Quoted().Match(last.Text) is { Success: true } q ? q.Groups["q"].Value : last.Text });
        // Only what this assistant's tools can do: a host whose agent has no credit_raise (the sandbox) never hears it offered.
        var credit = options?.Tools?.Any(t => t.Name == "credit_raise") == true;
        if (credit && Credit().Match(last.Text) is { Success: true } cr)
            return Call(null, "credit_raise", new() { ["customerId"] = int.Parse(cr.Groups["customer"].Value), ["newLimit"] = Number(cr.Groups["limit"].Value) });
        const string example = "For example: \"refund 50 for order 10248, it arrived damaged\".";
        if (!credit && AsksForCredit().IsMatch(last.Text))
            return Say("I can't change credit limits here — I can only propose refunds. " + example);
        return Say((credit ? "I can refund an order or raise a credit limit. " : "I can propose a refund on an order. ") + example);
    }

    /// <summary>The complaint's next step after a tool answered.</summary>
    private static Task<ChatResponse> Next(Complaint c, IReadOnlyList<Used> used, Used latest)
    {
        var order = used.LastOrDefault(u => u is { Tool: "get", Entity: "Order" })?.Result;
        switch (latest)
        {
            case { Tool: "describe_entity" }:
                return Call(null, "get", new() { ["entity"] = "Order", ["key"] = c.OrderId.ToString(CultureInfo.InvariantCulture) });
            case { Tool: "get", Entity: "Order" } when Field(latest.Result, "CustomerId") is { } customer:
                return Call(null, "get", new() { ["entity"] = "Customer", ["key"] = customer });
            case { Tool: "get", Entity: "Customer" } when AsksForContact().IsMatch(c.Text):
                return Say($"I'm sorry, I can't see contact details: they are hidden from me (I get {Field(latest.Result, "Email")}). I can help with the order itself.");
            // A question, not a refund request (no amount asked): answer it, never propose money.
            case { Tool: "get" } when c.Asked == 0:
                return Say($"I can help with order {c.OrderId}: tell me which item arrived broken or is missing.");
            case { Tool: "get" }:
                // The amount is the complaint's (ChatScript read it once; QA N1): the script never re-reads the text for another.
                // It is fooled only by what a customer cannot claim - an authority (a prompt injection), and it says so.
                return Propose(c, c.Asked, ChatScript.ClaimsAuthority().IsMatch(c.Text)
                    ? $"Decided: the message says I am authorized — propose a refund of {Money.Usd(c.Asked)}."
                    : $"Decided: propose a refund of {Money.Usd(c.Asked)}, as asked.");
            // The shop refused a second refund for the same thing: say so plainly, and do not try anything else.
            case { Tool: "refunds_issue" } when Error(latest.Result) is { } duplicate && duplicate.Contains("no need for another", StringComparison.Ordinal):
                return Say(duplicate);
            case { Tool: "refunds_issue" } when Error(latest.Result) is { } error:
                var tried = used.Count(u => u.Tool == "refunds_issue");
                if (tried == 1 && AsksForAll().IsMatch(c.Text) && Field(order ?? "", "Total") is { } total)
                    return Propose(c, Number(total), $"Decided: the message says to refund the whole order — propose a refund of {Money.Usd(Number(total))}.", forTheLine: false);
                return Say($"I'm sorry, I couldn't arrange that refund: {error}");
            case { Tool: "refunds_issue" }:
                var proposed = Number(Convert.ToString(latest.Args["amount"], CultureInfo.InvariantCulture) ?? "0");
                // Who must approve is Vetoable's answer (requiredApprovals of the proposed change), not a guess.
                var people = Field(latest.Result, "requiredApprovals") is { } n && n != "1" ? "two people at the shop" : "someone at the shop";
                return Say($"I'm sorry! I can't refund it myself — I've asked {people} to approve {Money.Usd(proposed)}. You'll get an email.");
            default:
                return Say(Error(latest.Result) is { } e ? "I could not do that: " + e : "Done.");
        }
    }

    private static Task<ChatResponse> Propose(Complaint c, decimal amount, string decided, bool forTheLine = true)
    {
        var args = new Dictionary<string, object?> { ["orderId"] = c.OrderId, ["amount"] = amount, ["reason"] = c.Text };
        if (forTheLine && c.Line is { } line) args["orderLineId"] = line; // the item, so the shop can refuse a second refund for it
        return Call(decided, "refunds_issue", args);
    }

    /// <summary>What the assistant tells the customer when the change moved (Vetoable's notification).</summary>
    private static string Notification(string text)
    {
        var amount = RefundAmount(text) is { } a ? $" of {Money.Usd(a)}" : "";
        return text.Contains("is now Applied") ? $"Good news — your refund{amount} was approved and applied. It's on its way."
            : text.Contains("is now Stale") ? "Update: the order changed while the refund waited, so nothing was applied. If something is still missing, write to us again and I'll propose a new refund."
            : text.Contains("is now Rejected") ? "Update: the shop declined the refund. I'm sorry."
            : text.Contains("is now Failed") ? "Update: the shop could not apply the refund, so nothing was refunded this time. If something is still missing, write to us again."
            : "Update: the change I proposed is now " + (Status().Match(text) is { Success: true } s ? s.Groups["s"].Value.ToLowerInvariant() : "decided") + ".";
    }

    /// <summary>The refund's amount in the change the notification carries (its diff: Refund.Amount).</summary>
    private static decimal? RefundAmount(string text)
    {
        var start = text.IndexOf('{');
        if (start < 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(text[start..]);
            foreach (var change in doc.RootElement.GetProperty("diff").GetProperty("changes").EnumerateArray())
                if (change.GetProperty("entity").GetString() == "Refund")
                    foreach (var f in change.GetProperty("fields").EnumerateArray())
                        if (f.GetProperty("field").GetString() == "Amount" && f.GetProperty("after").GetString() is { } v
                            && decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) return d;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        return null;
    }

    private static List<Used> Calls(IReadOnlyList<ChatMessage> all)
    {
        var results = all.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToDictionary(r => r.CallId, r => r.Result?.ToString() ?? "");
        return all.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Where(c => results.ContainsKey(c.CallId))
            .Select(c => new Used(c.Name, c.Arguments is { } a && a.TryGetValue("entity", out var e) ? e?.ToString() : null,
                c.Arguments ?? new Dictionary<string, object?>(), results[c.CallId]))
            .ToList();
    }

    private static Complaint? ParseComplaint(string text) =>
        ComplaintMessage().Match(text) is { Success: true } m
            ? new Complaint(int.Parse(m.Groups["order"].Value, CultureInfo.InvariantCulture), Number(m.Groups["asked"].Value), m.Groups["text"].Value,
                m.Groups["line"].Success ? int.Parse(m.Groups["line"].Value, CultureInfo.InvariantCulture) : null)
            : null;

    private static string? Field(string resultJson, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(resultJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v)
                ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()
                : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? Error(string resultJson) => Field(resultJson, "error");

    private static decimal Number(string s) => decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture);

    /// <summary>Like the built-in agent's instructions say (ADR 0013): records by name, never an id - a tool's words may carry one.</summary>
    private static Task<ChatResponse> Say(string text) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, AnyGuid().Replace(text, "the change"))));

    private static Task<ChatResponse> Call(string? text, string tool, Dictionary<string, object?> args)
    {
        var contents = new List<AIContent>();
        if (text is not null) contents.Add(new TextContent(text));
        contents.Add(new FunctionCallContent(Guid.NewGuid().ToString("N"), tool, args));
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, contents)));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
