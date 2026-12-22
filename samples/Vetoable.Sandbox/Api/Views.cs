using System.Text.Json;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Api;

/// <summary>A tool call as the SPA shows it: the tool's name and its arguments (JSON).</summary>
public sealed record ToolCallView(string Name, JsonElement? Args);

public sealed record RefusalView(string Title, string Detail);

/// <summary>
/// One item of the SPA's feed (its FeedItem union, by Kind): "complaint", "agentStep" or "email". An agentStep's Result is
/// what the agent got back, as JSON; ResultText is the same, byte for byte as the agent saw it. Step says which step it is
/// (read, decided, proposing, refused, proposed, reply...); Lane "customer-chat:{complaintId}" marks a reply to the customer.
/// </summary>
public sealed record FeedEntry(string Id, DateTimeOffset At, string Kind, string Text)
{
    public string? Lane { get; init; }
    public string? Step { get; init; }
    public string? ComplaintId { get; init; }
    public int? OrderId { get; init; }
    public decimal? Amount { get; init; }
    public ToolCallView? Tool { get; init; }
    public JsonElement? Result { get; init; }
    public string? ResultText { get; init; }
    public string? Outcome { get; init; }
    public RefusalView? Refusal { get; init; }
    public string? ChangesetId { get; init; }
    public bool Expand { get; init; }
    public bool Scripted { get; init; }
    public string? To { get; init; }
    public string? Name { get; init; }
    public string? Subject { get; init; }
    public string? Body { get; init; }
}

public static class FeedView
{
    public const string RefusedTitle = "Refused: nothing was proposed";

    /// <summary>The SPA's view of a feed item; null for the shop's own lines (they are in the history).</summary>
    public static FeedEntry? Of(FeedItem f) => f.Lane switch
    {
        "customer" => new FeedEntry($"feed-{f.Seq}", f.AtUtc, "complaint", f.Text)
            { ComplaintId = f.ComplaintId?.ToString(), OrderId = f.OrderId, Amount = f.Amount },
        "email" => new FeedEntry($"feed-{f.Seq}", f.AtUtc, "email", f.Text)
            { To = f.Email?.To, Name = f.Email?.Name, Subject = f.Email?.Subject, Body = f.Email?.Body, ChangesetId = f.ChangeSetId?.ToString(), OrderId = f.OrderId },
        "shop" => null,
        _ => new FeedEntry($"feed-{f.Seq}", f.AtUtc, "agentStep", f.Text)
        {
            Lane = f.Lane, Step = f.Kind, ComplaintId = f.ComplaintId?.ToString(), OrderId = f.OrderId,
            Tool = f.Tool is null ? null : new ToolCallView(f.Tool, Json(f.ToolArgs)),
            Result = Json(f.Result), ResultText = f.Result, Outcome = f.Outcome,
            Refusal = f.Outcome == "refused" && f.Kind == "refused" ? new RefusalView(RefusedTitle, f.Text) : null,
            ChangesetId = f.ChangeSetId?.ToString(), Expand = f.Expand, Scripted = f.Scripted,
        },
    };

    private static JsonElement? Json(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try { return JsonDocument.Parse(text).RootElement.Clone(); }
        catch (JsonException) { return JsonSerializer.SerializeToElement(text); }
    }
}

/// <summary>An audit entry's place in its chain: Prev is null for the first ("genesis").</summary>
public sealed record AuditLink(long Seq, string Hash, string? Prev);

/// <summary>
/// One line of the history (the SPA's HistoryEntry): a shop event, a step of a change from the audit log (with its link in
/// the hash chain and the record itself as Raw), or an email. Tampered: Verify finds this entry changed.
/// </summary>
public sealed record HistoryEntry(string Id, DateTimeOffset At, string Kind, string Text, string? ChangesetId, AuditLink? Audit, JsonElement? Raw)
{
    public bool Tampered { get; init; }
    public int? OrderId { get; init; }
    /// <summary>The change's title, "Refund $49.90 · order 10249".</summary>
    public string? Change { get; init; }
}

/// <summary>A line of an order; Refunded is what was refunded for this item (never more than Amount).</summary>
public sealed record OrderLineView(int Id, string Product, int Quantity, decimal Amount, decimal Refunded = 0);

/// <summary>GET /sandbox/orders/{id}: the order page of the shop, with its lines (Total is their sum).</summary>
public sealed record OrderDetail(int Id, int CustomerId, string Customer, string Contact, DateOnly OrderedOn, decimal Total, decimal Refunded,
    string Status, IReadOnlyList<OrderLineView> Lines);
