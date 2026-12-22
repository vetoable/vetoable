using Microsoft.EntityFrameworkCore;
using NorthwindOps;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Api;

public sealed record ChatRequest(int OrderId, string Text);

/// <summary>
/// The answer to a chat message. Understood: a complaint was filed (ComplaintId) with the amount the message asks for, and
/// the assistant's reply arrives on the stream. Not understood (or not English): nothing was filed; Reply and Suggestions
/// are the scripted assistant's honest answer.
/// </summary>
public sealed record ChatAnswer(bool Understood, int? ComplaintId, decimal? Asked, string? Reply, IReadOnlyList<string> Suggestions);

/// <summary>
/// POST /sandbox/chat: the shop's support chat. The server reads the message with the scripted assistant's own rules
/// (ChatScript) before anything is filed, so the client never guesses an amount and a message the script does not
/// understand never becomes a complaint or a refund.
/// </summary>
public static class Chat
{
    public static async Task<ChatAnswer> SendAsync(Cell cell, IServiceProvider services, ChatRequest body, SandboxLimits limits, CancellationToken ct)
    {
        var text = (body.Text ?? "").Trim();
        if (text.Length == 0 || text.Length > limits.MaxComplaintLength)
            throw new SandboxProblem(StatusCodes.Status400BadRequest, $"A message is 1 to {limits.MaxComplaintLength} characters.");
        // One message at a time per cell: two tabs sending the same complaint at once cannot both pass the "already" check (QA F1).
        await cell.ChatGate.WaitAsync(ct);
        // A message that meets a moment's lock in the cell's shared-cache database (a dry run, a read) is tried again, never
        // answered 500: nothing was filed by a try that failed (one SaveChanges). CI: one chat in four failed under load.
        try { return await Busy.RetryAsync(() => SendOneAsync(cell, services, body, text, limits, ct), ct); }
        finally { cell.ChatGate.Release(); }
    }

    private static async Task<ChatAnswer> SendOneAsync(Cell cell, IServiceProvider services, ChatRequest body, string text, SandboxLimits limits, CancellationToken ct)
    {
        var db = services.GetRequiredService<OpsContext>();
        if (!await db.Orders.AnyAsync(o => o.Id == body.OrderId, ct))
            throw new SandboxProblem(StatusCodes.Status404NotFound, $"Order {body.OrderId} does not exist.");
        var lines = await db.OrderLines.AsNoTracking().Where(l => l.OrderId == body.OrderId).OrderBy(l => l.Id).ToListAsync(ct);
        var reading = ChatScript.Read(text, lines, await ClosedAsync(services, lines, ct));
        switch (reading.Intent)
        {
            case ChatIntent.Question:
                // Contact details: the assistant tries to read them (and gets ***). No money asked, so no amount at all.
                var (question, _) = await Complaints.FileAsync(cell, new ComplaintRequest(body.OrderId, 0m, text), limits, ct, question: true);
                return new ChatAnswer(true, question, null, null, []);
            case ChatIntent.Complaint:
                if (await AlreadyAsync(cell, services, body.OrderId, reading, ct) is { } already) return new ChatAnswer(false, null, reading.Asked, already.Reply, already.Suggestions);
                var (id, _) = await Complaints.FileAsync(cell, new ComplaintRequest(body.OrderId, reading.Asked, text, OrderLineId: reading.Line?.Id), limits, ct);
                return new ChatAnswer(true, id, reading.Asked, null, []);
            default:
                return new ChatAnswer(false, null, null, reading.Reply, reading.Suggestions);
        }
    }

    /// <summary>
    /// Any refund that already covers the item, or the part asked: the assistant says so instead of filing another (QA T2, T4).
    /// Real data, not the client's: the item's own refunds (its line), a refund for it waiting in Vetoable's store, and a
    /// refund on the whole order that was asked about this item (its reason names it). A partly refunded item still has the
    /// rest: the assistant says how much is left. (Two chats at the same moment can both pass this; the shop's rule then stops
    /// the second at apply.)
    /// </summary>
    private static async Task<(string Reply, IReadOnlyList<string> Suggestions)?> AlreadyAsync(Cell cell, IServiceProvider services, int orderId, ChatReading reading, CancellationToken ct)
    {
        if (reading.Line is not { } line) return null; // an amount on the whole order: the order-total rule decides
        var item = ChatScript.Keyword(line.Product);
        var what = $"the {item}";
        // Filed a moment ago and the assistant is still on it (no proposal yet): it is the same request (QA F1).
        var db0 = services.GetRequiredService<OpsContext>();
        foreach (var id in await db0.Complaints.AsNoTracking().Where(c => c.OrderId == orderId && c.OrderLineId == line.Id).Select(c => c.Id).ToListAsync(ct))
            if (cell.Agent.Working(id))
                return ($"The assistant is already working on a refund for {what} — no need for another.", []);
        var waiting = await WaitingAsync(services, ct);
        if (waiting.Lines.TryGetValue(line.Id, out var amount))
            return ($"A refund of {Money.Usd(amount)} for {what} is already waiting for approval — no need for another.", []);
        if (waiting.OnOrder.FirstOrDefault(w => w.OrderId == orderId && Names(w.Reason, item)) is { Reason: not null } onOrder)
            return ($"A refund of {Money.Usd(onOrder.Amount)} on the whole order for {what} is already waiting for approval — no need for another.", []);
        var db = services.GetRequiredService<OpsContext>();
        var orderLevel = (await db.Refunds.AsNoTracking().Where(r => r.OrderId == orderId && r.OrderLineId == null).ToListAsync(ct))
            .FirstOrDefault(r => Names(r.Reason, item));
        if (orderLevel is not null)
            return ($"A refund of {Money.Usd(orderLevel.Amount)} on the whole order for {what} already covers it — no need for another.", []);
        var left = line.Amount - line.Refunded;
        if (left <= 0) return ($"{Cap(what)} {ChatScript.IsAre(item)} already fully refunded — no need for another.", []);
        if (line.Refunded > 0 && reading.Asked > left)
            return ($"{Money.Usd(line.Refunded)} of {Money.Usd(line.Amount)} was already refunded for {what}; I can ask for up to {Money.Usd(left)} more.",
                [$"Refund {Money.Usd(left)} for {what}."]);
        return null;
    }

    /// <summary>The refund's reason (the customer's words) is about this item.</summary>
    private static bool Names(string? reason, string item) =>
        reason is not null && System.Text.RegularExpressions.Regex.IsMatch(reason, $@"\b{System.Text.RegularExpressions.Regex.Escape(ChatScript.Stem(item))}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private sealed record WaitingOnOrder(int OrderId, decimal Amount, string? Reason);

    /// <summary>Refunds waiting in Vetoable's store: for items (by order line) and on whole orders (with their reason).</summary>
    private static async Task<(Dictionary<int, decimal> Lines, List<WaitingOnOrder> OnOrder)> WaitingAsync(IServiceProvider services, CancellationToken ct)
    {
        var lines = new Dictionary<int, decimal>();
        var onOrder = new List<WaitingOnOrder>();
        foreach (var cs in await services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending, ChangeSetStatus.Approved], 500, ct))
        {
            if (cs.Action.ActionName != "refunds.issue" || cs.RevertOf is not null) continue;
            using var args = System.Text.Json.JsonDocument.Parse(cs.Action.ArgumentsJson);
            var r = args.RootElement;
            if (!r.TryGetProperty("amount", out var a)) continue;
            if (r.TryGetProperty("orderLineId", out var l) && l.ValueKind == System.Text.Json.JsonValueKind.Number) lines[l.GetInt32()] = a.GetDecimal();
            else if (r.TryGetProperty("orderId", out var o) && o.TryGetInt32(out var orderId))
                onOrder.Add(new(orderId, a.GetDecimal(), r.TryGetProperty("reason", out var why) ? why.GetString() : null));
        }
        return (lines, onOrder);
    }

    /// <summary>Items fully refunded or waiting: the replies never suggest them again (QA N7).</summary>
    private static async Task<IReadOnlySet<int>> ClosedAsync(IServiceProvider services, IReadOnlyList<OrderLine> lines, CancellationToken ct)
    {
        var waiting = (await WaitingAsync(services, ct)).Lines;
        return lines.Where(l => l.Refunded >= l.Amount || waiting.ContainsKey(l.Id)).Select(l => l.Id).ToHashSet();
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
