using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Xunit.Abstractions;

namespace Vetoable.Matrix.Tests;

/// <summary>
/// Seeded random action flows (final review 4; plan T6.4): loads, reused stubs, Clear, Detach, delete and re-add, new rows and
/// saves in any order. The same seed gives the same writes in dry-run and at apply.
/// </summary>
public sealed class RandomFlowActions(ShopDb db)
{
    private static readonly int[] Ids = [1048, 1049, 1050];
    private static readonly string[] Regions = ["ON", "QC"];

    [AgentAction("flow.run")]
    public async Task Run(int seed, CancellationToken ct)
    {
        var rnd = new Random(seed);
        var stub = new Order();
        var held = new List<Order>();
        var next = 3000;
        for (var step = 0; step < 12; step++)
        {
            var id = Ids[rnd.Next(Ids.Length)];
            bool Tracked(int key) => db.ChangeTracker.Entries<Order>().Any(e => e.Entity.Id == key);
            switch (rnd.Next(9))
            {
                case 0 or 1: // load and change
                    var o = await db.Orders.SingleAsync(x => x.Id == id, ct);
                    if (rnd.Next(2) == 0) o.Region = Regions[rnd.Next(2)]; else o.Status = "S" + step;
                    held.Add(o);
                    break;
                case 2: // one stub for many rows
                    if (Tracked(id) || db.Entry(stub).State != EntityState.Detached) break;
                    stub.Id = id;
                    db.Attach(stub);
                    stub.Status = "Stub" + step;
                    db.Entry(stub).Property(x => x.Status).IsModified = true;
                    break;
                case 3 or 4:
                    await db.SaveChangesAsync(ct);
                    break;
                case 5:
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    break;
                case 6: // detach something (after saving it)
                    await db.SaveChangesAsync(ct);
                    if (held.Count > 0) db.Entry(held[rnd.Next(held.Count)]).State = EntityState.Detached;
                    break;
                case 7: // re-key a detached object: must not matter
                    if (held.FirstOrDefault(h => db.Entry(h).State == EntityState.Detached) is { } d) d.Id = Ids[rnd.Next(Ids.Length)];
                    break;
                case 8: // a new row, sometimes deleted and added back
                    var n = new Order { Id = next++, Customer = "N", Region = Regions[rnd.Next(2)] };
                    db.Add(n);
                    await db.SaveChangesAsync(ct);
                    if (rnd.Next(2) == 0)
                    {
                        db.Remove(n);
                        await db.SaveChangesAsync(ct);
                        n.Region = Regions[rnd.Next(2)];
                        db.Add(n);
                    }
                    break;
            }
        }
        await db.SaveChangesAsync(ct);
    }
}

[Collection("db")]
public class RandomFlowTests(Databases dbs, ITestOutputHelper output)
{
    private static readonly Principal Jordan = Principal.Human("jordan");

    public static IEnumerable<object[]> Seeds()
    {
        foreach (var p in new[] { Provider.Sqlite, Provider.Postgres, Provider.SqlServer })
            for (var seed = 0; seed < (p == Provider.Sqlite ? 120 : 25); seed++)
                yield return [p, seed];
    }

    private static Dictionary<int, (string Region, string Status)> Orders(Shop shop) =>
        shop.Query(db => db.Orders.AsNoTracking().ToDictionary(o => o.Id, o => (o.Region, o.Status)));

    /// <summary>
    /// Invariants: (1) every row the apply changed is in the diff, with the values shown, and nothing else changed; (2) every row in the diff was in Jordan's
    /// scope before and is after; (3) a refusal writes nothing.
    /// </summary>
    [Theory, MemberData(nameof(Seeds))]
    public async Task A_random_flow_writes_exactly_what_was_shown_and_stays_in_scope(Provider p, int seed)
    {
        await using var shop = new Shop(true, useDatabase: dbs.Fresh(p), extra: s => s.AddScoped<RandomFlowActions>(),
            configureVetoable: v => { v.AddActions<RandomFlowActions>(); v.AddRowScope<Order>(who => who.Id == "jordan" ? o => o.Region == "ON" : o => true); });
        shop.Query(db => { db.Orders.Add(new Order { Id = 1050, Customer = "Cleo", Region = "ON" }); return db.SaveChanges(); });
        var before = Orders(shop);

        var author = seed % 2 == 0 ? Principal.Human("priya") : Jordan; // Priya sees every row: real applies; Jordan: scope
        ChangeSet cs;
        try { cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("flow.run", new { seed }), author, InitiatorKind.Human); }
        catch (Exception ex) when (ex is VetoableException or DbUpdateException or InvalidOperationException)
        {
            output.WriteLine($"{p} seed {seed}: refused: {ex.Message}");
            Assert.Equal(before, Orders(shop)); // (3)
            return;
        }
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"));
        var after = Orders(shop);
        output.WriteLine($"{p} seed {seed}: {done.Status}; " + string.Join(" | ", cs.Diff.Changes.Select(c => $"{c.Key} {c.Kind}")));
        if (done.Status != ChangeSetStatus.Applied) { Assert.Equal(before, after); return; }

        var shown = cs.Diff.Changes.Where(c => c.Entity == "Order").ToDictionary(c => int.Parse(c.Key));
        foreach (var id in before.Keys.Union(after.Keys))
        {
            var was = before.TryGetValue(id, out var b) ? b : default((string Region, string Status)?);
            var now = after.TryGetValue(id, out var a) ? a : default((string Region, string Status)?);
            if (Equals(was, now)) continue;
            Assert.True(shown.ContainsKey(id), $"{p} seed {seed}: order {id} changed but is not shown"); // (1)
            var row = shown[id];
            if (now is { } n)
            {
                if (row.Fields.FirstOrDefault(f => f.Field == "Region") is { } r) Assert.Equal(n.Region, r.After);
                if (row.Fields.FirstOrDefault(f => f.Field == "Status") is { } st) Assert.Equal(n.Status, st.After);
            }
        }
        foreach (var (id, row) in shown) // shown rows really are what the database holds now
        {
            if (row.Kind == ChangeKind.Deleted) Assert.False(after.ContainsKey(id), $"{p} seed {seed}: {id} shown deleted but exists");
            else Assert.True(after.ContainsKey(id), $"{p} seed {seed}: {id} shown but missing");
        }
        foreach (var (id, row) in shown.Where(_ => author == Jordan)) // (2)
        {
            if (before.TryGetValue(id, out var b)) Assert.Equal("ON", b.Region);
            if (after.TryGetValue(id, out var a)) Assert.Equal("ON", a.Region);
        }
    }
}
