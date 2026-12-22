using Microsoft.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests.Visibility;

/// <summary>The actions that make the rows of the visibility grid: each makes one kind of row of a diff, by the app's own code.</summary>
public sealed class GridActions(ShopDb db, IVetoableOutbox outbox, IVetoableValues values)
{
    private Task<Order> Order(int id, CancellationToken ct) => db.Orders.SingleAsync(o => o.Id == id, ct);
    private DbSet<Dictionary<string, object>> Pins => db.Set<Dictionary<string, object>>("OrderPin");

    [AgentAction("grid.order_status", Description = "Set an order's status")]
    public async Task OrderStatus(int orderId, string status, CancellationToken ct)
    {
        var order = await Order(orderId, ct);
        order.Status = status;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.courier_hire", Description = "Hire a courier")]
    public async Task CourierHire(string name, string city, CancellationToken ct)
    {
        db.Add(new Courier { Name = name, Home = new ParcelAddress { Street = "1 Main", ZipCode = "11111", City = city } });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.order_delete", Description = "Delete an order")]
    public async Task OrderDelete(int orderId, CancellationToken ct)
    {
        db.Orders.Remove(await Order(orderId, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.pin_note", Description = "Change the note of a pinned label")]
    public async Task PinNote(int pinId, string note, CancellationToken ct)
    {
        (await Pins.FindAsync([pinId], ct))!["Note"] = note;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.pin_move", Description = "Move a pinned label to another order")]
    public async Task PinMove(int pinId, int orderId, CancellationToken ct)
    {
        (await Pins.FindAsync([pinId], ct))!["OrderId"] = orderId;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.role_grant", Description = "Grant a role")]
    public async Task RoleGrant(string userId, string role, CancellationToken ct)
    {
        db.UserRoles.Add(new UserRole { UserId = userId, Role = role });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.role_revoke", Description = "Revoke a role")]
    public async Task RoleRevoke(string userId, string role, CancellationToken ct)
    {
        db.UserRoles.Remove(await db.UserRoles.SingleAsync(r => r.UserId == userId && r.Role == role, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.refund_note", Description = "Note a refund on an order")]
    public async Task RefundNote(int orderId, string reason, CancellationToken ct)
    {
        db.Refunds.Add(new Refund { OrderId = orderId, Amount = 1m, Reason = reason });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.contact_rename", Description = "Rename a contact")]
    public async Task ContactRename(int id, string name, CancellationToken ct)
    {
        (await db.Contacts.SingleAsync(c => c.Id == id, ct)).Name = name;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.attachment_price", Description = "Price a file")]
    public async Task AttachmentPrice(int id, decimal price, CancellationToken ct)
    {
        (await db.Attachments.SingleAsync(a => a.Id == id, ct)).Price = price;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.parcel_move", Description = "Send a parcel elsewhere")]
    public async Task ParcelMove(int id, string city, string phone, CancellationToken ct)
    {
        var parcel = await db.Parcels.SingleAsync(p => p.Id == id, ct);
        parcel.Dest.City = city;
        parcel.Sender.Phone = phone;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Renames one ledger and, as an aggregate's code often does, stamps another: that row's only change is a stamped field.</summary>
    [AgentAction("grid.ledger_rename_touch", Description = "Rename a ledger and stamp another")]
    public async Task LedgerRenameTouch(int id, string title, int otherId, CancellationToken ct)
    {
        (await db.Ledgers.SingleAsync(l => l.Id == id, ct)).Title = title;
        (await db.Ledgers.SingleAsync(l => l.Id == otherId, ct)).LastModified = values.UtcNow();
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.memo_text", Description = "Rewrite a memo")]
    public async Task MemoText(int id, string text, CancellationToken ct)
    {
        (await db.Set<Dictionary<string, object>>("Memo").FindAsync([id], ct))!["Text"] = text;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.shipment_cancel", Description = "Cancel a shipment")]
    public async Task ShipmentCancel(Guid id, CancellationToken ct)
    {
        db.Shipments.Remove(await db.Shipments.SingleAsync(s => s.Id == id, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("grid.hold_two", Description = "Put two orders on hold and tell the customers")]
    public async Task HoldTwo(int first, int second, string status, CancellationToken ct)
    {
        foreach (var o in await db.Orders.Where(o => o.Id == first || o.Id == second).ToListAsync(ct)) o.Status = status;
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("email", $"Orders {first} and {second} are now {status}"); // an effect whose words name both rows
    }
}
