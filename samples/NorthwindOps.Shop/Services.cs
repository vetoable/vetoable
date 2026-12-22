using Microsoft.EntityFrameworkCore;
using Vetoable;

namespace NorthwindOps;

/// <summary>
/// The app's own business code. The same methods serve its UI and, through vetoable.json, the agent: Vetoable runs them in a
/// dry run, shows the diff, and runs them again only after people approve. Messages go through IVetoableOutbox, so nothing is
/// sent from a dry run.
/// </summary>
public sealed class RefundService(OpsContext db, IVetoableOutbox outbox)
{
    // sandbox:begin code
    public async Task IssueRefund(int orderId, decimal amount, string reason, int? orderLineId = null, CancellationToken ct = default)
    {
        var order = await db.Orders.Include(o => o.Customer).SingleOrDefaultAsync(o => o.Id == orderId, ct)
                    ?? throw new BusinessRuleException($"Order {orderId} does not exist.");
        if (amount <= 0) throw new BusinessRuleException("A refund must be positive.");
        var lines = await db.OrderLines.Where(l => l.OrderId == orderId).ToListAsync(ct);
        var refunded = OrderRefunds.Refunded(order, lines);
        if (refunded + amount > order.Total)
            throw new BusinessRuleException($"Order {orderId} was {Money.Usd(order.Total)}; {Money.Usd(refunded)} is already refunded.");
        // An item's refund writes only its line; a refund on the order as a whole, only the order. Never a shared total.
        if (orderLineId is { } lineId) WithinItem(orderId, lines.SingleOrDefault(l => l.Id == lineId), lineId, amount).Refunded += amount;
        else order.RefundedOnOrder += amount;
        var refund = new Refund { OrderId = orderId, OrderLineId = orderLineId, Amount = amount, Reason = reason };
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct);
        // The customer's data goes in as references (outbox.Field): approvers see it only if they may, the email gets it at sending.
        var (to, name) = (outbox.Field(order.Customer!, c => c.Email), outbox.Field(order.Customer!, c => c.ContactName));
        var email = RefundEmail.For(to, name, orderId, amount, outbox.Ref(refund));
        outbox.Enqueue("email", $"Tell {to}: refund of {Money.Usd(amount)} for order {orderId}",
            System.Text.Json.JsonSerializer.Serialize(email, System.Text.Json.JsonSerializerOptions.Web)); // sent only after apply
    }
    // sandbox:end

    /// <summary>
    /// The shop's rule for refunding an item (an order line): its refunds together never more than what it cost - several
    /// partial refunds are fine (QA T4). Two different lines at the same price are two items. It holds for any caller - a
    /// person, the scripted assistant, a real model - and again at apply: of two refunds for one item approved, the second sees
    /// the first (its line moved: stale, or more than the price: refused) and applies nothing.
    /// </summary>
    private static OrderLine WithinItem(int orderId, OrderLine? line, int lineId, decimal amount)
    {
        if (line is null) throw new BusinessRuleException($"Order {orderId} has no line {lineId}.");
        if (line.Refunded >= line.Amount)
            throw new BusinessRuleException($"The {line.Product} on order {orderId} is already fully refunded: no need for another.");
        if (line.Refunded + amount > line.Amount)
            throw new BusinessRuleException(line.Refunded == 0
                ? $"The {line.Product} on order {orderId} cost {Money.Usd(line.Amount)}; a refund for it can't be more."
                : $"The {line.Product} on order {orderId} cost {Money.Usd(line.Amount)} and {Money.Usd(line.Refunded)} of it is already refunded: at most {Money.Usd(line.Amount - line.Refunded)} more.");
        return line;
    }
}

/// <summary>The email a customer gets about a refund. The refund's number is known only once it is saved.</summary>
public sealed record RefundEmail(string To, string Name, string Subject, string Body, int OrderId)
{
    public static RefundEmail For(string to, string name, int orderId, decimal amount, string refundNumber) => new(
        to, name, $"Your refund of {Money.Usd(amount)} for order {orderId}",
        $"Dear {name},\n\nyour refund of {Money.Usd(amount)} for order {orderId} is on its way (refund no. {refundNumber}). " +
        "It usually reaches your account in 3 to 5 business days.\n\nNorthwind Supply, customer care", orderId);
}

public sealed class CreditService(OpsContext db)
{
    public async Task RaiseCreditLimit(int customerId, decimal newLimit, CancellationToken ct)
    {
        var customer = await db.Customers.SingleOrDefaultAsync(c => c.Id == customerId, ct) ?? throw new BusinessRuleException($"Customer {customerId} does not exist.");
        if (newLimit <= customer.CreditLimit) throw new BusinessRuleException("The new limit must be higher.");
        if (newLimit > customer.CreditLimit * 2) throw new BusinessRuleException("At most double the limit in one step.");
        customer.CreditLimit = newLimit;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// The shop's own code when a customer complains. It saves the complaint and, in the same SaveChanges, enqueues the domain event
/// "trigger:complaint": the agent starts only if the complaint was saved (ADR 0008 §4).
/// </summary>
public sealed class ComplaintService(OpsContext db, IVetoableOutbox outbox)
{
    public async Task<int> File(int orderId, decimal askedRefund, string text, CancellationToken ct, int? orderLineId = null)
    {
        if (!await db.Orders.AnyAsync(o => o.Id == orderId, ct)) throw new BusinessRuleException($"Order {orderId} does not exist.");
        if (orderLineId is { } l && !await db.OrderLines.AnyAsync(x => x.Id == l && x.OrderId == orderId, ct))
            throw new BusinessRuleException($"Order {orderId} has no line {l}.");
        var complaint = new Complaint { OrderId = orderId, OrderLineId = orderLineId, AskedRefund = askedRefund, Text = text };
        db.Complaints.Add(complaint);
        outbox.Enqueue("trigger:complaint", $"Complaint about order {orderId}",
            System.Text.Json.JsonSerializer.Serialize(new { orderId, orderLineId, askedRefund, text }));
        await db.SaveChangesAsync(ct);
        return complaint.Id;
    }
}
