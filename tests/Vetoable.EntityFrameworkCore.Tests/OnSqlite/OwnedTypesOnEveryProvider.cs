// The SQLite cases of tests/Vetoable.Matrix.Tests/OwnedTypesOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>
/// ADR 0027 on every provider: owned types (OwnsOne in the owner's table, in a table of its own, one type under two owners) are
/// fields of their owner - "Dest.Street" of Parcel - in the diff, masked like any sensitive field, and taken back like any row.
/// </summary>
[Collection("sqlite-db")]
public class OwnedTypesOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private const string Marker = "17 Marker Street";

    private Shop Shop(Provider p) => new(useDatabase: dbs.Fresh(p), seed: true);

    private static async Task<ChangeSet> Apply(Shop s, string action, object args)
    {
        var cs = await s.Vetoable.ProposeAsync(s.Actions.Call(action, args), Jordan, InitiatorKind.Human);
        var done = await s.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{action}: {done.Status} {done.StatusReason}");
        return done;
    }

    private static async Task<ChangeSet> TakeBack(Shop s, ChangeSet original)
    {
        var revert = await s.Vetoable.ProposeRevertAsync(original.Id, Jordan);
        var done = await s.Vetoable.ApproveAsync(revert.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"take back: {done.Status} {done.StatusReason}");
        return done;
    }

    private static Task<ChangeSet> Ship(Shop s, int id = 7) =>
        Apply(s, "parcels.ship", new { id, label = "books", street = Marker, zip = "90210", city = "Kyiv", phone = "+1 555 0100" });

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Owned_rows_are_fields_of_their_owner_in_the_diff_and_the_model(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await Ship(shop);

        var change = Assert.Single(cs.Diff.Changes); // no "ParcelAddress" rows of their own
        Assert.Equal(("Parcel", "7", ChangeKind.Added), (change.Entity, change.Key, change.Kind));
        Assert.Contains(change.Fields, f => f is { Field: "Dest.Street", Before: null, After: Marker });
        Assert.Contains(change.Fields, f => f is { Field: "Dest.City", After: "Kyiv" });
        Assert.Contains(change.Fields, f => f is { Field: "Sender.Phone", After: "+1 555 0100" }); // the table of its own
        Assert.DoesNotContain(change.Fields, f => f.Field.StartsWith("Pickup.", StringComparison.Ordinal)); // optional, not set

        var parcel = shop.Services.GetRequiredService<SemanticModel>().Entity("Parcel")!;
        Assert.True(parcel.Fields.Single(f => f.Name == "Dest.Street").Sensitive);
        Assert.True(parcel.Fields.Single(f => f.Name == "Pickup.ZipCode").Sensitive); // the attribute of the class covers every path
        Assert.False(parcel.Fields.Single(f => f.Name == "Dest.City").Sensitive);
        Assert.False(parcel.Fields.Single(f => f.Name == "Dest.Street").DirectEdit);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_agents_view_masks_owned_sensitive_fields_like_any_other(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await Ship(shop);
        var view = new AgentView(shop.Services.GetRequiredService<SemanticModel>(), new PermissionGate(shop.Auth, new AgentProfiles()), Principal.Human("jordan"));
        var shown = (await view.DiffAsync(cs.Diff, default)).Changes.Single().Fields;
        Assert.Contains(shown, f => f is { Field: "Dest.Street", After: IVetoableQuery.Masked });
        Assert.Contains(shown, f => f is { Field: "Dest.ZipCode", After: IVetoableQuery.Masked });
        Assert.Contains(shown, f => f is { Field: "Dest.City", After: "Kyiv" });
        Assert.DoesNotContain(Marker, string.Join("|", shown.Select(f => f.After)));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Changing_adding_and_removing_an_owned_row_each_take_back(Provider p)
    {
        await using var shop = Shop(p);
        await Ship(shop);

        var moved = await Apply(shop, "parcels.move", new { id = 7, street = "2 New Street", zip = "10001" });
        Assert.Equal(["Dest.Street", "Dest.ZipCode"], moved.Diff.Changes.Single().Fields.Select(f => f.Field).Order());
        await TakeBack(shop, moved);
        Assert.Equal((Marker, "90210"), shop.Query(db => db.Parcels.Where(x => x.Id == 7).Select(x => new { x.Dest.Street, x.Dest.ZipCode }).AsEnumerable().Select(x => (x.Street, x.ZipCode)).Single()));

        var pickup = await Apply(shop, "parcels.set_pickup", new { id = 7, street = "5 Depot Road" });
        Assert.Contains(pickup.Diff.Changes.Single().Fields, f => f is { Field: "Pickup.Street", Before: null, After: "5 Depot Road" });
        await TakeBack(shop, pickup);
        Assert.Null(shop.Query(db => db.Parcels.Single(x => x.Id == 7).Pickup));

        await Apply(shop, "parcels.set_pickup", new { id = 7, street = "5 Depot Road" });
        var cleared = await Apply(shop, "parcels.clear_pickup", new { id = 7 });
        Assert.Contains(cleared.Diff.Changes.Single().Fields, f => f is { Field: "Pickup.Street", Before: "5 Depot Road", After: null });
        await TakeBack(shop, cleared);
        Assert.Equal("5 Depot Road", shop.Query(db => db.Parcels.Single(x => x.Id == 7).Pickup!.Street));

        var called = await Apply(shop, "parcels.call_sender", new { id = 7, phone = "+1 555 0199" });
        Assert.Equal(["Sender.Phone"], called.Diff.Changes.Single().Fields.Select(f => f.Field));
        await TakeBack(shop, called);
        Assert.Equal("+1 555 0100", shop.Query(db => db.Parcels.Single(x => x.Id == 7).Sender.Phone));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task An_inserted_and_a_deleted_owner_with_owned_rows_take_back(Provider p)
    {
        await using var shop = Shop(p);
        var shipped = await Ship(shop);
        var discarded = await Apply(shop, "parcels.discard", new { id = 7 });
        Assert.Contains(discarded.Diff.Changes.Single().Fields, f => f is { Field: "Dest.Street", Before: Marker, After: null });
        await TakeBack(shop, discarded); // put back, owned rows with it
        Assert.Equal((Marker, "Kyiv", "+1 555 0100"), shop.Query(db => db.Parcels.Where(x => x.Id == 7)
            .Select(x => new { x.Dest.Street, x.Dest.City, x.Sender.Phone }).AsEnumerable().Select(x => (x.Street, x.City, x.Phone)).Single()));
        await TakeBack(shop, shipped); // the insert taken back: the owner and its owned rows are gone
        Assert.Empty(shop.Query(db => db.Parcels.ToList()));
        Assert.Equal(0, shop.Query(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM \"ParcelSenders\"").Single()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_new_owner_with_a_generated_key_shows_its_owned_row_under_it(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await Apply(shop, "couriers.hire", new { name = "Nora", street = Marker });
        var proposed = Assert.Single(cs.Diff.Changes);
        Assert.Equal(("Courier", "+1"), (proposed.Entity, proposed.Key));
        Assert.Contains(proposed.Fields, f => f is { Field: "Home.Street", After: Marker });
        var applied = Assert.Single(cs.AppliedDiff!.Changes);
        Assert.Equal(shop.Query(db => db.Couriers.Single().Id).ToString(), applied.Key); // the real key, once
        await TakeBack(shop, cs);
        Assert.Empty(shop.Query(db => db.Couriers.ToList()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task An_owned_field_changed_between_approval_and_apply_makes_it_stale(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
        var ship = await shop.Vetoable.ProposeAsync(shop.Actions.Call("parcels.ship", new { id = 7, label = "books", street = Marker, zip = "90210", city = "Kyiv", phone = "1" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(ship.Id, Priya);
        await shop.Vetoable.ApplyAsync(ship.Id, Priya);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("parcels.move", new { id = 7, street = "2 New Street", zip = "10001" }), Jordan, InitiatorKind.Human);
        shop.Query(db => { db.Parcels.Single(x => x.Id == 7).Dest.ZipCode = "99999"; return db.SaveChanges(); });
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        var done = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Stale, done.Status);
        Assert.Equal("Dest.ZipCode", done.Moved!.Field);
    }
}
