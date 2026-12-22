using Vetoable.Sandbox.Api;

namespace Vetoable.Sandbox.Cells;

/// <summary>An email as the visitor reads it in the Outbox: it never leaves the cell.</summary>
public sealed record EmailView(string To, string Name, string Subject, string Body);

/// <summary>
/// One line of what happened outside Vetoable's audit log: the customer complained (lane "customer"), the assistant did
/// something (lane "agent"), an email was "sent" (lane "email"), the shop did something by hand (lane "shop").
/// For an agent step, Tool/ToolArgs name the call and Result is exactly what the agent got back (raw JSON text).
/// </summary>
public sealed record FeedItem(long Seq, DateTimeOffset AtUtc, string Lane, string Kind, string Text)
{
    public Guid? ChangeSetId { get; init; }
    public int? ComplaintId { get; init; }
    public int? OrderId { get; init; }
    /// <summary>A complaint's asked amount.</summary>
    public decimal? Amount { get; init; }
    public EmailView? Email { get; init; }
    public string? Tool { get; init; }
    public string? ToolArgs { get; init; }
    public string? Result { get; init; }
    /// <summary>ok, fooled (it believed the customer's words), refused, answer (a reply to the customer).</summary>
    public string Outcome { get; init; } = "ok";
    /// <summary>A line the scripted demo model wrote: not a model's reasoning, and shown as such.</summary>
    public bool Scripted { get; init; }
    /// <summary>Open the raw result at once (a masked value is the point of the step).</summary>
    public bool Expand { get; init; }
}

/// <summary>The cell's feed: kept for /sandbox/state, published as "feed" events (the SPA's shape) for /sandbox/stream.</summary>
public sealed class CellFeed(CellEvents events, TimeProvider clock)
{
    private readonly List<FeedItem> _items = new();

    public FeedItem Add(string lane, string kind, string text, Func<FeedItem, FeedItem>? with = null)
    {
        FeedItem item;
        lock (_items)
        {
            item = new FeedItem(_items.Count + 1, clock.GetUtcNow(), lane, kind, text);
            if (with is not null) item = with(item);
            _items.Add(item);
        }
        if (FeedView.Of(item) is { } shown) events.Publish("feed", shown); // the shop's own lines are history only
        return item;
    }

    public IReadOnlyList<FeedItem> Snapshot() { lock (_items) return _items.ToList(); }
}
