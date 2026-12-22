using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NorthwindOps;
using Vetoable.Sandbox.Api;

namespace Vetoable.Sandbox.Cells;

/// <summary>
/// Emails never leave the sandbox: the effect handler for "email" writes the message to the cell's feed, where the visitor's
/// inbox shows it as the real email it would be. The image has no SMTP or HTTP client that could send it.
/// </summary>
public sealed class SandboxEmails(CellFeed feed) : IVetoableEffectHandler
{
    public string Kind => "email";

    public Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        var email = JsonSerializer.Deserialize<EmailView>(message.PayloadJson, JsonSerializerOptions.Web)
                    ?? throw new InvalidOperationException("An email without a payload.");
        using var payload = JsonDocument.Parse(message.PayloadJson);
        int? order = payload.RootElement.TryGetProperty("orderId", out var o) && o.TryGetInt32(out var id) ? id : null;
        feed.Add("email", "sent", $"Email sent to {email.Name}: {email.Subject}",
            i => i with { ChangeSetId = message.ChangeSetId == Guid.Empty ? null : message.ChangeSetId, Email = email, OrderId = order });
        return Task.CompletedTask;
    }
}

/// <summary>
/// Every ChangeSet event the store wrote (proposed, approved, applied, stale...) goes to the cell's streams as the change's
/// card as it is now (the SPA's ChangeSet), with the CloudEvent's type. Delivery is at least once, so a repeat is dropped.
/// </summary>
public sealed class CellChangeSetEvents(CellEvents events, IServiceProvider services) : IVetoableEventHandler
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        if (message.ChangeSetId == Guid.Empty) return;
        lock (_seen) if (!_seen.Add(message.Id)) return;
        if (await services.GetRequiredService<IChangeSetStore>().GetAsync(message.ChangeSetId, ct) is not { } cs) return;
        var card = await ChangeCards.CardAsync(services, cs, ct);
        events.Publish("changeset", card with { Event = ChangeSetEvent.FromCloudEvent(message.PayloadJson).Type });
    }
}

/// <summary>An order as the shop's screens show it (the SPA's Order).</summary>
public sealed record OrderRow(int Id, int CustomerId, string Customer, string Contact, DateOnly OrderedOn, decimal Total, decimal Refunded, string Status);

/// <summary>The orders the sandbox lists; an "order" event goes out when one of them changed (applied, refunded by hand...).</summary>
public sealed class CellOrders(CellEvents events)
{
    public const int Shown = 6;
    private Dictionary<int, OrderRow> _last = new();

    public static async Task<List<OrderRow>> ReadAsync(OpsContext db, CancellationToken ct)
    {
        var rows = await db.Orders.AsNoTracking().OrderBy(o => o.Id).Take(Shown)
            .Select(o => new { o.Id, o.CustomerId, o.Customer!.Company, o.Customer.ContactName, o.OrderedOn, o.Total }).ToListAsync(ct);
        var refunds = await OrderRefunds.ReadAllAsync(db, ct); // read from the lines: no refund writes a shared order total
        return rows.Select(o => new OrderRow(o.Id, o.CustomerId, o.Company, o.ContactName, o.OrderedOn, o.Total,
            refunds.GetValueOrDefault(o.Id).Refunded, refunds.GetValueOrDefault(o.Id).Status ?? "Shipped")).ToList();
    }

    public async Task PublishChangesAsync(OpsContext db, CancellationToken ct)
    {
        var now = await ReadAsync(db, ct);
        lock (this)
        {
            foreach (var row in now.Where(r => _last.TryGetValue(r.Id, out var before) && before != r)) events.Publish("order", row);
            _last = now.ToDictionary(r => r.Id);
        }
    }
}

/// <summary>New or changed history lines go out as "history" events (a tampered entry is sent again, now changed).</summary>
public sealed class CellHistory(CellEvents events)
{
    private readonly Dictionary<string, HistoryEntry> _sent = new(StringComparer.Ordinal);

    public void Publish(IEnumerable<HistoryEntry> rows)
    {
        lock (_sent)
            foreach (var row in rows)
            {
                if (_sent.TryGetValue(row.Id, out var before) && before.Text == row.Text && before.Tampered == row.Tampered && before.Audit == row.Audit) continue;
                _sent[row.Id] = row;
                events.Publish("history", row);
            }
    }
}
