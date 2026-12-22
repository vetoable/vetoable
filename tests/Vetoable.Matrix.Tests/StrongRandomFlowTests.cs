using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Xunit.Abstractions;

namespace Vetoable.Matrix.Tests;

/// <summary>
/// Final review 5 (strong oracle): a stronger random flow. Two entities (Order with client keys, Refund with generated keys and an FK with a
/// database cascade), fresh stubs per edit (their C# initializers are EF's originals), reused stubs, Clear, Detach, new rows,
/// moving children to new rows, deleting new rows after Clear. Oracle for Priya: every column of every row, before AND after,
/// against the database; for Jordan: scope of every shown row, before and after.
/// </summary>
public sealed class StrongFlowActions(ShopDb db)
{
    private static readonly int[] Ids = [1048, 1049, 1050];
    private static readonly string[] Regions = ["ON", "QC"];

    [AgentAction("k5flow.run")]
    public async Task Run(int seed, bool mostlyOn, CancellationToken ct)
    {
        var rnd = new Random(seed);
        var reused = new Order();
        var held = new List<object>();
        var created = new List<int>();
        var next = 3000;
        string Reg() => mostlyOn && rnd.Next(4) != 0 ? "ON" : Regions[rnd.Next(2)];
        bool Tracked(int key) => db.ChangeTracker.Entries<Order>().Any(e => e.Entity.Id == key);
        for (var step = 0; step < 14; step++)
        {
            var id = rnd.Next(4) == 0 && created.Count > 0 ? created[rnd.Next(created.Count)] : Ids[rnd.Next(Ids.Length)];
            if (mostlyOn && id == 1049 && rnd.Next(8) != 0) id = 1048;
            switch (rnd.Next(15))
            {
                case 0: // load and change
                {
                    if (await db.Orders.SingleOrDefaultAsync(x => x.Id == id, ct) is not { } o) break;
                    if (rnd.Next(2) == 0) o.Region = Reg(); else o.Status = "S" + step;
                    held.Add(o);
                    break;
                }
                case 1: // a fresh stub per edit: its initializer values are EF's originals
                {
                    if (Tracked(id)) break;
                    var s = new Order { Id = id };
                    db.Attach(s);
                    if (rnd.Next(2) == 0) { s.Region = Reg(); db.Entry(s).Property(x => x.Region).IsModified = true; }
                    else { s.Status = "F" + step; db.Entry(s).Property(x => x.Status).IsModified = true; }
                    held.Add(s);
                    break;
                }
                case 2: // one stub for many rows
                    if (Tracked(id) || db.Entry(reused).State != EntityState.Detached) break;
                    reused.Id = id;
                    db.Attach(reused);
                    reused.Status = "R" + step;
                    db.Entry(reused).Property(x => x.Status).IsModified = true;
                    break;
                case 3:
                    await db.SaveChangesAsync(ct);
                    break;
                case 4:
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    break;
                case 5:
                    await db.SaveChangesAsync(ct);
                    if (held.Count > 0) db.Entry(held[rnd.Next(held.Count)]).State = EntityState.Detached;
                    break;
                case 6: // a new order, sometimes deleted and added back
                {
                    var n = new Order { Id = next++, Customer = "N", Region = Reg() };
                    db.Add(n);
                    await db.SaveChangesAsync(ct);
                    created.Add(n.Id);
                    if (rnd.Next(3) == 0)
                    {
                        db.Remove(n);
                        await db.SaveChangesAsync(ct);
                        n.Region = Reg();
                        db.Add(n);
                    }
                    break;
                }
                case 7: // a new refund (generated key) for an order
                    if (!await db.Orders.AnyAsync(x => x.Id == id, ct)) break;
                    db.Add(new Refund { OrderId = id, Amount = 1m + step, Reason = "new" + step });
                    await db.SaveChangesAsync(ct);
                    break;
                case 8: // move an existing refund to another order (often a new one)
                {
                    await db.SaveChangesAsync(ct);
                    var refunds = await db.Refunds.AsNoTracking().Select(r => r.Id).OrderBy(r => r).ToListAsync(ct);
                    if (refunds.Count == 0 || !await db.Orders.AnyAsync(x => x.Id == id, ct)) break;
                    var pick = refunds[rnd.Next(refunds.Count)];
                    var r = await db.Refunds.SingleAsync(x => x.Id == pick, ct);
                    r.OrderId = id;
                    await db.SaveChangesAsync(ct);
                    break;
                }
                case 9: // delete an order created in this run, through a stub, after Clear
                {
                    if (created.Count == 0) break;
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    var victim = created[rnd.Next(created.Count)];
                    if (!await db.Orders.AnyAsync(x => x.Id == victim, ct)) break;
                    db.Remove(new Order { Id = victim });
                    await db.SaveChangesAsync(ct);
                    created.Remove(victim);
                    break;
                }
                case 10: // change a refund through a stub
                {
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    var refunds = await db.Refunds.AsNoTracking().Select(r => r.Id).OrderBy(r => r).ToListAsync(ct);
                    if (refunds.Count == 0) break;
                    var s = new Refund { Id = refunds[rnd.Next(refunds.Count)] };
                    db.Attach(s);
                    s.Reason = "stub" + step;
                    db.Entry(s).Property(x => x.Reason).IsModified = true;
                    break;
                }
                case 12: // move an existing refund under a new order, then delete that order (the cascade must be shown or refused)
                {
                    // Always refused (the cascade is not shown): in a quarter of the flows, in half on SQL Server, where only the
                    // cascade check (no fact check) can catch it.
                    if (seed % (db.Database.IsSqlServer() ? 2 : 4) != 0) break;
                    await db.SaveChangesAsync(ct);
                    var refundIds = await db.Refunds.AsNoTracking().Select(r => r.Id).OrderBy(r => r).ToListAsync(ct);
                    if (refundIds.Count == 0) break;
                    var host = new Order { Id = next++, Customer = "H", Region = Reg() };
                    db.Add(host);
                    await db.SaveChangesAsync(ct);
                    var pickId = refundIds[rnd.Next(refundIds.Count)];
                    var moved = await db.Refunds.SingleAsync(x => x.Id == pickId, ct);
                    moved.OrderId = host.Id;
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    db.Remove(new Order { Id = host.Id });
                    await db.SaveChangesAsync(ct);
                    break;
                }
                case 13: // change an existing row, then delete it through a fresh stub (final review 6, F2-del)
                {
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    if (rnd.Next(2) == 0)
                    {
                        var refundIds = await db.Refunds.AsNoTracking().Select(r => r.Id).OrderBy(r => r).ToListAsync(ct);
                        if (refundIds.Count == 0) break;
                        var rid = refundIds[rnd.Next(refundIds.Count)];
                        var edit = new Refund { Id = rid };
                        db.Attach(edit);
                        edit.Reason = "gone" + step;
                        db.Entry(edit).Property(x => x.Reason).IsModified = true;
                        await db.SaveChangesAsync(ct);
                        db.ChangeTracker.Clear();
                        db.Remove(new Refund { Id = rid });
                    }
                    else
                    {
                        if (!await db.Orders.AnyAsync(x => x.Id == id, ct) || await db.Refunds.AnyAsync(r => r.OrderId == id, ct)) break;
                        var edit = new Order { Id = id };
                        db.Attach(edit);
                        edit.Status = "Closing" + step;
                        db.Entry(edit).Property(x => x.Status).IsModified = true;
                        await db.SaveChangesAsync(ct);
                        db.ChangeTracker.Clear();
                        db.Remove(new Order { Id = id });
                    }
                    await db.SaveChangesAsync(ct);
                    break;
                }
                case 14: // a refund stub with a stale foreign key, then delete the order the stub claims (final review 7, F3-fake, F3-mod)
                {
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    var refunds = await db.Refunds.AsNoTracking().Select(r => new { r.Id, r.OrderId }).OrderBy(r => r.Id).ToListAsync(ct);
                    var orders = await db.Orders.AsNoTracking().Select(o => o.Id).OrderBy(o => o).ToListAsync(ct);
                    if (refunds.Count == 0 || orders.Count < 2) break;
                    var pick = refunds[rnd.Next(refunds.Count)];
                    var stale = orders.Where(o => o != pick.OrderId).ElementAt(rnd.Next(orders.Count - 1));
                    var stub = new Refund { Id = pick.Id, OrderId = stale }; // EF believes it is under "stale"; the database says otherwise
                    db.Attach(stub);
                    if (rnd.Next(2) == 0) db.Remove(stub);
                    else
                    {
                        stub.Reason = "stale" + step;
                        db.Entry(stub).Property(x => x.Reason).IsModified = true; // its foreign key is not written
                    }
                    db.Remove(new Order { Id = stale });
                    await db.SaveChangesAsync(ct);
                    break;
                }
                case 11: // re-key a detached object: must not matter
                    if (held.OfType<Order>().FirstOrDefault(h => db.Entry(h).State == EntityState.Detached) is { } d) d.Id = Ids[rnd.Next(Ids.Length)];
                    break;
            }
        }
        await db.SaveChangesAsync(ct);
    }
}

[Collection("db")]
public class StrongRandomFlowTests(Databases dbs, ITestOutputHelper output)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    public static IEnumerable<object[]> Seeds()
    {
        foreach (var p in new[] { Provider.Sqlite, Provider.Postgres, Provider.SqlServer })
            for (var seed = 0; seed < (p == Provider.Sqlite ? 160 : 60); seed++)
                yield return [p, seed];
    }

    private sealed record Snap(Dictionary<string, Dictionary<string, string?>> Rows);

    private static Snap Read(Shop shop) => new(shop.Query(db =>
    {
        var rows = new Dictionary<string, Dictionary<string, string?>>();
        foreach (var o in db.Orders.AsNoTracking().ToList())
            rows[$"Order {o.Id}"] = new() { ["Region"] = o.Region, ["Status"] = o.Status, ["Customer"] = o.Customer };
        foreach (var r in db.Refunds.AsNoTracking().ToList())
            rows[$"Refund {r.Id}"] = new() { ["OrderId"] = r.OrderId.ToString(), ["Reason"] = r.Reason };
        return rows;
    }));

    [Theory, MemberData(nameof(Seeds))]
    public async Task A_random_flow_shows_every_column_it_writes_before_and_after(Provider p, int seed)
    {
        var scoped = seed % 3 == 2; // a third of the flows are Jordan's
        await using var shop = new Shop(true, useDatabase: dbs.Fresh(p), extra: s => s.AddScoped<StrongFlowActions>(),
            configureVetoable: v =>
            {
                v.AddActions<StrongFlowActions>();
                if (!scoped) return; // Priya's flows run without row scope, so only the diff and cascade checks can catch a hidden write
                v.AddRowScope<Order>(who => who.Id == "jordan" ? o => o.Region == "ON" : o => true);
                v.AddRowScope<Refund, Order>(r => r.Order);
            });
        shop.Query(db =>
        {
            db.Orders.Add(new Order { Id = 1050, Customer = "Cleo", Region = "ON" });
            db.Refunds.Add(new Refund { OrderId = 1048, Amount = 2m, Reason = "seed" });
            db.Refunds.Add(new Refund { OrderId = 1050, Amount = 3m, Reason = "seed2" });
            return db.SaveChanges();
        });
        var before = Read(shop);
        var author = scoped ? Jordan : Priya;
        ChangeSet cs;
        try { cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("k5flow.run", new { seed, mostlyOn = scoped }), author, InitiatorKind.Human); }
        catch (Exception ex) when (ex is VetoableException or DbUpdateException or InvalidOperationException)
        {
            output.WriteLine($"{p} seed {seed} {author.Id}: refused: {ex.Message}");
            return;
        }
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"));
        var after = Read(shop);
        output.WriteLine($"{p} seed {seed} {author.Id}: {done.Status} {done.StatusReason}");
        if (done.Status != ChangeSetStatus.Applied) return;
        var shown = done.AppliedDiff!.Changes.ToDictionary(c => $"{c.Entity} {c.Key}");
        var problems = new List<string>();

        foreach (var key in before.Rows.Keys.Union(after.Rows.Keys).Union(shown.Keys).Order())
        {
            before.Rows.TryGetValue(key, out var was);
            after.Rows.TryGetValue(key, out var now);
            shown.TryGetValue(key, out var row);
            var changed = was is null != now is null || was is not null && now is not null && was.Any(f => now[f.Key] != f.Value);
            if (!changed && row is null) continue;
            if (row is null) { problems.Add($"{key} changed but is not shown"); continue; }
            if (!changed) { problems.Add($"{key} shown {row.Kind} but the database did not change"); continue; }
            var kind = was is null ? ChangeKind.Added : now is null ? ChangeKind.Deleted : ChangeKind.Modified;
            if (row.Kind != kind) problems.Add($"{key} shown {row.Kind}, the database says {kind}");
            foreach (var col in (was ?? now)!.Keys)
            {
                var b = was?[col]; var a = now?[col];
                var f = row.Fields.FirstOrDefault(x => x.Field == col);
                if (b != a && f is null) problems.Add($"{key}.{col} {b}->{a} is not shown");
                if (f is not null && (f.Before != b || f.After != a)) // every kind: deleted rows' before, added rows' after
                    problems.Add($"{key}.{col} shown {f.Before}->{f.After}, the database {b}->{a}");
            }
            if (scoped)
            {
                string? RegionOf(Dictionary<string, Dictionary<string, string?>> rows, Dictionary<string, string?>? r) =>
                    r is null ? null : r.TryGetValue("Region", out var reg) ? reg : rows.TryGetValue($"Order {r["OrderId"]}", out var o) ? o["Region"] : "?";
                if (was is not null && RegionOf(before.Rows, was) != "ON") problems.Add($"{key} was outside Jordan's scope");
                if (now is not null && RegionOf(after.Rows, now) != "ON") problems.Add($"{key} ends outside Jordan's scope");
            }
        }
        foreach (var x in problems) output.WriteLine("  PROBLEM " + x);
        Assert.True(problems.Count == 0, $"{p} seed {seed}: " + string.Join("; ", problems));
    }
}
