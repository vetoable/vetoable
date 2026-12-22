using System.Text.Json;

namespace NorthwindOps;

/// <summary>Names people read instead of code names (the sandbox and its history).</summary>
public static class Readable
{
    public static string Action(string? name) => name switch
    {
        "refunds.issue" => "Refund",
        "credit.raise" => "Credit limit",
        "vetoable.revert" => "Undo",
        _ => name ?? "",
    };

    public static string Tool(string? tool) => tool switch
    {
        "refunds_issue" => "Refund",
        "credit_raise" => "Credit limit",
        _ => tool ?? "",
    };

    public static string Args(string? json)
    {
        if (string.IsNullOrEmpty(json)) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var parts = doc.RootElement.EnumerateObject().Where(p => p.Name != "reason")
                .Select(p => $"{p.Name} {(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText())}");
            return "(" + string.Join(", ", parts) + ")";
        }
        catch (JsonException) { return ""; }
    }

    public static string Event(string e) => e switch
    {
        "Proposed" => "proposed",
        "ApprovalAdded" => "approved (1 more needed)",
        "Approved" => "approved",
        "Rejected" => "rejected",
        "Withdrawn" => "withdrew",
        "Applied" => "applied",
        "Reverted" => "taken back",
        "Reinstated" => "reinstated",
        _ => e.ToLowerInvariant(),
    };

    /// <summary>"Ceramic vase, blue" → "ceramic vase (blue)"; "Linen napkins" → "linen napkins": an item as a sentence names it.</summary>
    public static string Item(string product)
    {
        var parts = product.Split(',', 2, StringSplitOptions.TrimEntries);
        var name = parts[0].ToLowerInvariant();
        return parts.Length == 2 && parts[1].Length > 0 ? $"{name} ({parts[1]})" : name;
    }

    /// <summary>"priya via agent:assistant" → "Assistant for Priya"; "nora" → "Nora".</summary>
    public static string Who(string auditId)
    {
        static string Name(string id) => id.StartsWith("agent:", StringComparison.Ordinal) ? Cap(id["agent:".Length..]) : Cap(id);
        static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
        var via = auditId.Split(" via ");
        return via.Length == 2 ? $"{Name(via[1])} for {Name(via[0])}" : Name(auditId);
    }
}
