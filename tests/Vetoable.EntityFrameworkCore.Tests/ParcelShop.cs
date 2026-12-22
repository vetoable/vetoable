using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>An address that two owners use (ADR 0027): the attribute sits on the owned class, so it covers every path.</summary>
public sealed class ParcelAddress
{
    [Sensitive] public string Street { get; set; } = "";
    [Sensitive] public string ZipCode { get; set; } = "";
    public string City { get; set; } = "";
}

public sealed class ParcelContact
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = ""; // sensitive through vetoable.json in the tests that say so
}

/// <summary>OwnsOne in the owner's table (Dest, optional Pickup) and OwnsOne in a table of its own (Sender), as eShopOnWeb's Order does.</summary>
public sealed class Parcel
{
    public int Id { get; set; }
    public string Label { get; set; } = "";
    public ParcelAddress Dest { get; set; } = new();
    public ParcelAddress? Pickup { get; set; }
    public ParcelContact Sender { get; set; } = new();
}

/// <summary>A key the database makes: its owned address is shown on a "+n" row and keyed by the real id after apply.</summary>
public sealed class Courier
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public ParcelAddress Home { get; set; } = new();
}

public sealed class ParcelService(ShopDb db)
{
    [AgentAction("parcels.ship")]
    public async Task Ship(int id, string label, string street, string zip, string city, string phone, CancellationToken ct)
    {
        db.Add(new Parcel { Id = id, Label = label, Dest = new ParcelAddress { Street = street, ZipCode = zip, City = city }, Sender = new ParcelContact { Name = "Sam", Phone = phone } });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("parcels.move")]
    public async Task Move(int id, string street, string zip, string reason = "", CancellationToken ct = default)
    {
        var p = await db.Set<Parcel>().SingleAsync(x => x.Id == id, ct);
        p.Dest.Street = street;
        p.Dest.ZipCode = zip;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("parcels.set_pickup")]
    public async Task SetPickup(int id, string street, CancellationToken ct)
    {
        (await db.Set<Parcel>().SingleAsync(x => x.Id == id, ct)).Pickup = new ParcelAddress { Street = street, ZipCode = "00000", City = "Lviv" };
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("parcels.clear_pickup")]
    public async Task ClearPickup(int id, CancellationToken ct)
    {
        (await db.Set<Parcel>().SingleAsync(x => x.Id == id, ct)).Pickup = null;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("parcels.call_sender")]
    public async Task CallSender(int id, string phone, CancellationToken ct)
    {
        (await db.Set<Parcel>().SingleAsync(x => x.Id == id, ct)).Sender.Phone = phone;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("parcels.discard")]
    public async Task Discard(int id, CancellationToken ct)
    {
        db.Remove(await db.Set<Parcel>().SingleAsync(x => x.Id == id, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("couriers.hire")]
    public async Task Hire(string name, string street, CancellationToken ct)
    {
        db.Add(new Courier { Name = name, Home = new ParcelAddress { Street = street, ZipCode = "11111", City = "Kyiv" } });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>What an ABP or Identity action throws: a business or framework exception that is none of Vetoable's.</summary>
    [AgentAction("parcels.explode")]
    public Task Explode(int id, CancellationToken ct = default) =>
        throw new FrameworkBusinessException($"Parcel {id} was not found. Server=db.internal;Password=hunter2");
}

public sealed class FrameworkBusinessException(string message) : Exception(message);
