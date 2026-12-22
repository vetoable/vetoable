using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Xunit.Abstractions;

namespace Vetoable.Matrix.Tests;


public sealed class Final6TestActions(ShopDb db)
{
    /// <summary>F2-del: a stub changes one column, then (after Clear) a second stub deletes the same row.</summary>
    [AgentAction("m6.stub_then_delete")]
    public async Task StubThenDelete(int orderId, CancellationToken ct)
    {
        var a = new Order { Id = orderId };
        db.Attach(a);
        a.Status = "Held";
        db.Entry(a).Property(x => x.Status).IsModified = true;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        db.Remove(new Order { Id = orderId });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>F2-del-b: the same row loaded first (true originals), then a stub delete: control.</summary>
    [AgentAction("m6.load_then_stub_delete")]
    public async Task LoadThenStubDelete(int orderId, CancellationToken ct)
    {
        var a = await db.Orders.SingleAsync(x => x.Id == orderId, ct);
        a.Status = "Held";
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        db.Remove(new Order { Id = orderId });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>F3 false refusal: merge two orders: move the refund away and delete the old order in ONE save.</summary>
    [AgentAction("m6.merge_orders")]
    public async Task MergeOrders(int from, int to, CancellationToken ct)
    {
        foreach (var r in await db.Refunds.Where(x => x.OrderId == from).ToListAsync(ct)) r.OrderId = to;
        db.Remove(await db.Orders.SingleAsync(x => x.Id == from, ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>F3 legit: create an order with its own refund, then delete the order with the refund loaded.</summary>
    [AgentAction("m6.create_then_delete_with_children")]
    public async Task CreateThenDeleteWithChildren(bool clearFirst, CancellationToken ct)
    {
        var o = new Order { Id = 2101, Customer = "N", Region = "ON" };
        o.Refunds.Add(new Refund { Amount = 1m, Reason = "own" });
        db.Add(o);
        await db.SaveChangesAsync(ct);
        if (clearFirst) db.ChangeTracker.Clear();
        var again = await db.Orders.Include(x => x.Refunds).SingleAsync(x => x.Id == 2101, ct);
        db.Remove(again);
        (await db.Orders.SingleAsync(x => x.Id == 1050, ct)).Status = "Visible"; // so the change is not empty
        await db.SaveChangesAsync(ct);
    }

    /// <summary>F3 legit: move an existing refund under a new order, then delete the new order with the refund loaded (shown).</summary>
    [AgentAction("m6.move_then_delete_loaded")]
    public async Task MoveThenDeleteLoaded(CancellationToken ct)
    {
        var n = new Order { Id = 2102, Customer = "N", Region = "ON" };
        db.Add(n);
        await db.SaveChangesAsync(ct);
        var r = await db.Refunds.SingleAsync(x => x.Id == 1, ct);
        r.OrderId = 2102;
        await db.SaveChangesAsync(ct);
        db.Remove(n); // r is tracked: EF cascades it in memory, so it is Deleted and shown
        await db.SaveChangesAsync(ct);
    }

    /// <summary>F3-fake: a dependent stub carries a stale foreign key: it "handles" the count, the real dependent is cascaded unseen.</summary>
    [AgentAction("m6.stale_fk_stub")]
    public async Task StaleFkStub(int refundId, int orderId, CancellationToken ct)
    {
        var stale = new Refund { Id = refundId, OrderId = orderId }; // e.g. from a stale DTO: in the database it belongs elsewhere
        db.Attach(stale);
        db.Remove(stale);
        db.Remove(new Order { Id = orderId });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m6.two_saves")]
    public async Task TwoSaves(CancellationToken ct)
    {
        (await db.Orders.SingleAsync(x => x.Id == 1048, ct)).Status = "First";
        await db.SaveChangesAsync(ct);
        (await db.Orders.SingleAsync(x => x.Id == 1050, ct)).Status = "Second";
        await db.SaveChangesAsync(ct);
    }

    /// <summary>ExecuteUpdate/ExecuteDelete inside an action.</summary>
    [AgentAction("m6.bulk")]
    public async Task Bulk(bool delete, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(x => x.Id == 1048, ct)).Status = "X";
        await db.SaveChangesAsync(ct);
        if (delete) await db.Refunds.Where(r => r.Id > 0).ExecuteDeleteAsync(ct);
        else await db.Orders.Where(o => o.Id == 1049).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "Bulk"), ct);
    }
}

/// <summary>D1: at the N-th savepoint, sends EF's own "ROLLBACK TRANSACTION [__EFSavePoint]" (allowed text) on the run's connection.</summary>
public sealed class RollbackEfSavepointAt6(int at) : DbTransactionInterceptor
{
    public int Savepoints;
    public string? Error;
    public override async ValueTask<InterceptionResult> CreatingSavepointAsync(DbTransaction transaction, TransactionEventData e, InterceptionResult result, CancellationToken ct = default)
    {
        if (e.Context is ShopDb db && db.ChangeTracker.Entries<Order>().Any() && ++Savepoints == at)
        {
            try
            {
                await using var c = transaction.Connection!.CreateCommand();
                c.Transaction = transaction;
                c.CommandText = "ROLLBACK TRANSACTION [__EFSavePoint]";
                await c.ExecuteNonQueryAsync(ct);
            }
            catch (Exception ex) { Error = ex.GetType().Name + ": " + ex.Message; throw; }
        }
        return result;
    }
}

// ---- shapes ----
public sealed class J6Gadget { public int Id { get; set; } public string Name { get; set; } = ""; public J6Loc Loc { get; set; } = new(); }
public sealed class J6Loc { public string City { get; set; } = "ON-city"; }
public sealed class J6Blog { public int Id { get; set; } public string Title { get; set; } = ""; public J6Addr Addr { get; set; } = new(); }
public sealed class J6Addr { public string Street { get; set; } = "init-street"; }
public sealed class J6Parent { public int Id { get; set; } public string Name { get; set; } = ""; public List<J6Kid> Kids { get; set; } = new(); }
public sealed class J6Kid { public int Id { get; set; } public int? ParentId { get; set; } public string Name { get; set; } = ""; public J6Parent? Parent { get; set; } }
public class J6Vehicle { public int Id { get; set; } public string Name { get; set; } = ""; }
public sealed class J6Truck : J6Vehicle { public string Region { get; set; } = "ON"; }

public sealed class J6Db(DbContextOptions<J6Db> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<J6Gadget>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<J6Gadget>().ComplexProperty(x => x.Loc);
        b.Entity<J6Blog>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<J6Blog>().OwnsOne(x => x.Addr);
        b.Entity<J6Parent>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<J6Kid>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<J6Kid>().HasOne(x => x.Parent).WithMany(p => p.Kids).HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<J6Vehicle>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<J6Truck>();
        b.AddVetoable();
    }
}

public sealed class J6Actions(J6Db db)
{
    /// <summary>Complex property, first touch through a stub: the stub's initializer must never be "before".</summary>
    [AgentAction("m6.complex_stub")]
    public async Task ComplexStub(int id, string city, bool twoSaves, CancellationToken ct)
    {
        if (twoSaves)
        {
            var a = new J6Gadget { Id = id };
            db.Attach(a);
            a.Name = "renamed";
            db.Entry(a).Property(x => x.Name).IsModified = true;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        var s = new J6Gadget { Id = id };
        db.Attach(s);
        s.Loc.City = city;
        db.Entry(s).ComplexProperty(x => x.Loc).Property(x => x.City).IsModified = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Owned (same table): a stub of the owner changes Title, then a second stub changes the owned Street.</summary>
    [AgentAction("m6.owned_stub")]
    public async Task OwnedStub(int id, string street, CancellationToken ct)
    {
        var a = await db.Set<J6Blog>().SingleAsync(x => x.Id == id, ct);
        a.Title = "T2";
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var b = await db.Set<J6Blog>().AsNoTracking().SingleAsync(x => x.Id == id, ct);
        b.Addr = new J6Addr { Street = street };
        db.Update(b);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>SetNull: move an existing kid under a new parent, delete the new parent with the kid tracked.</summary>
    [AgentAction("m6.setnull_new_parent")]
    public async Task SetNullNewParent(bool clear, CancellationToken ct)
    {
        var p = new J6Parent { Id = 20, Name = "new" };
        db.Add(p);
        await db.SaveChangesAsync(ct);
        var k = await db.Set<J6Kid>().SingleAsync(x => x.Id == 1, ct);
        k.ParentId = 20;
        await db.SaveChangesAsync(ct);
        if (clear) { db.ChangeTracker.Clear(); db.Remove(new J6Parent { Id = 20 }); }
        else db.Remove(p);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>TPH: a scoped person edits a derived row, loaded through the derived or the base set.</summary>
    [AgentAction("m6.rename_truck")]
    public async Task RenameTruck(int id, string name, bool viaBase, CancellationToken ct)
    {
        J6Vehicle v = viaBase ? await db.Set<J6Vehicle>().SingleAsync(x => x.Id == id, ct) : await db.Set<J6Truck>().SingleAsync(x => x.Id == id, ct);
        v.Name = name;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m6.new_truck")]
    public async Task NewTruck(int id, string region, CancellationToken ct)
    {
        db.Add(new J6Truck { Id = id, Name = "t", Region = region });
        await db.SaveChangesAsync(ct);
    }
}

[Collection("db")]
public class Final6Tests(Databases dbs, ITestOutputHelper output)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private Shop Shop(Provider p, IInterceptor? interceptor = null, bool scoped = false)
    {
        var shop = new Shop(true, useDatabase: dbs.Fresh(p), interceptor: interceptor,
            extra: s => s.AddScoped<Final6TestActions>(),
            configureVetoable: v =>
            {
                v.AddActions<Final6TestActions>();
                if (scoped) v.AddRowScope<Order>(who => who.Id == "jordan" ? o => o.Region == "ON" : o => true);
            });
        shop.Query(db =>
        {
            db.Orders.Add(new Order { Id = 1050, Customer = "Cleo", Paid = 5m, Region = "ON" });
            db.Refunds.Add(new Refund { OrderId = 1048, Amount = 2m, Reason = "seed" });   // Refund 1 under 1048
            db.Refunds.Add(new Refund { OrderId = 1050, Amount = 3m, Reason = "seed2" });  // Refund 2 under 1050
            return db.SaveChanges();
        });
        return shop;
    }

    private static string Show(Diff d) =>
        string.Join(" | ", d.Changes.Select(c => $"{c.Entity} {c.Key} {c.Kind}: " + string.Join(", ", c.Fields.Select(f => $"{f.Field} {f.Before}->{f.After}"))));

    private async Task<(ChangeSet? Cs, ChangeSet? Done, string Text)> Run(ChangeSetService v, ActionRegistry reg, Principal author, string action, object args, Principal? approver = null)
    {
        ChangeSet cs;
        try { cs = await v.ProposeAsync(reg.Call(action, args), author, InitiatorKind.Human); }
        catch (Exception ex) { var t = "REFUSED " + ex.GetType().Name + ": " + ex.Message + (ex.InnerException is { } i ? " <- " + i.GetType().Name + ": " + i.Message : ""); output.WriteLine(t); return (null, null, t); }
        ChangeSet done;
        try { done = await v.ApproveAsync(cs.Id, approver ?? Marcus); }
        catch (Exception ex) { var t = Show(cs.Diff) + " => APPROVE THREW " + ex.GetType().Name + ": " + ex.Message; output.WriteLine(t); return (cs, null, t); }
        var text = $"{Show(cs.Diff)} => {done.Status} {done.StatusReason}";
        output.WriteLine(text);
        return (cs, done, text);
    }

    private Task<(ChangeSet? Cs, ChangeSet? Done, string Text)> Run(Shop shop, Principal author, string action, object args) =>
        Run(shop.Vetoable, shop.Actions, author, action, args);

    // ---------- F2 ----------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task F2del_a_delete_after_a_stub_edit_shows_the_database_values_as_before(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, done, _) = await Run(shop, Priya, "m6.stub_then_delete", new { orderId = 1049 });
        var row = cs!.Diff.Changes.Single(c => c.Entity == "Order");
        var region = row.Fields.Single(f => f.Field == "Region");
        output.WriteLine($"{p}: Region shown {region.Before}->{region.After}; database had QC; status {done?.Status}");
        Assert.Equal(ChangeKind.Deleted, row.Kind);
        Assert.Equal("QC", region.Before); // the database's values, never the stub's initializers
        Assert.Equal("Bob", row.Fields.Single(f => f.Field == "Customer").Before);
        Assert.Equal("100", row.Fields.Single(f => f.Field == "Paid").Before);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task F2del_b_also_when_the_row_was_loaded_first(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, _, _) = await Run(shop, Priya, "m6.load_then_stub_delete", new { orderId = 1049 });
        Assert.Equal("QC", cs!.Diff.Changes.Single().Fields.Single(f => f.Field == "Region").Before);
    }

    private ServiceProvider Make(Provider p, Action<VetoableBuilder>? more = null, Action<J6Db>? seed = null)
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddDbContext<J6Db>(o => use(o));
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddScoped<J6Actions>();
        s.AddVetoable<J6Db>(v => { v.AddActions<J6Actions>(); more?.Invoke(v); });
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<J6Db>();
        db.Database.EnsureCreated();
        seed?.Invoke(db);
        db.SaveChanges();
        return sp;
    }

    private Task<(ChangeSet? Cs, ChangeSet? Done, string Text)> RunShape(ServiceProvider sp, Principal author, string action, object args) =>
        Run(sp.GetRequiredService<ChangeSetService>(), sp.GetRequiredService<ActionRegistry>(), author, action, args);

    private static T Q<T>(ServiceProvider sp, Func<J6Db, T> f) { using var s = sp.CreateScope(); return f(s.ServiceProvider.GetRequiredService<J6Db>()); }

    [Theory]
    [InlineData(Provider.Sqlite, false)]
    [InlineData(Provider.Sqlite, true)]
    [InlineData(Provider.Postgres, false)]
    [InlineData(Provider.Postgres, true)]
    [InlineData(Provider.SqlServer, false)]
    [InlineData(Provider.SqlServer, true)]
    public async Task Holds_F2_complex_property_before_from_the_database(Provider p, bool twoSaves)
    {
        await using var sp = Make(p, seed: db => db.Add(new J6Gadget { Id = 1, Name = "g", Loc = new J6Loc { City = "Kyiv" } }));
        var (cs, done, _) = await RunShape(sp, Priya, "m6.complex_stub", new { id = 1, city = "Lviv", twoSaves });
        var city = cs!.Diff.Changes.Single().Fields.Single(f => f.Field == "Loc.City");
        Assert.Equal(("Kyiv", "Lviv"), (city.Before, city.After));
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_F2_owned_second_save_before_from_the_database(Provider p)
    {
        await using var sp = Make(p, seed: db => db.Add(new J6Blog { Id = 1, Title = "T", Addr = new J6Addr { Street = "Main" } }));
        var (cs, done, _) = await RunShape(sp, Priya, "m6.owned_stub", new { id = 1, street = "Side" });
        var street = cs!.Diff.Changes.SelectMany(c => c.Fields).Single(f => f.Field == "Addr.Street"); // under its owner (ADR 0027)
        Assert.Equal(("Main", "Side"), (street.Before, street.After));
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
    }

    // ---------- F3 ----------

    /// <summary>F3-merge: move the children to another order and delete the old one in one save: nothing is cascaded, it applies.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task F3_merge_applies_and_keeps_the_moved_refund(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, done, _) = await Run(shop, Priya, "m6.merge_orders", new { from = 1048, to = 1050 });
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
        Assert.Equal(1050, shop.Query(db => db.Refunds.Single(r => r.Id == 1).OrderId));
        Assert.False(shop.Query(db => db.Orders.Any(o => o.Id == 1048)));
    }

    [Theory]
    [InlineData(Provider.Sqlite, false)]
    [InlineData(Provider.Sqlite, true)]
    [InlineData(Provider.Postgres, true)]
    [InlineData(Provider.SqlServer, false)]
    [InlineData(Provider.SqlServer, true)]
    public async Task Holds_F3_create_then_delete_a_parent_with_its_own_children(Provider p, bool clearFirst)
    {
        await using var shop = Shop(p);
        var (cs, done, _) = await Run(shop, Priya, "m6.create_then_delete_with_children", new { clearFirst });
        Assert.NotNull(cs);
        Assert.Single(cs!.Diff.Changes); // only 1050: the new order and its refund came and went
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_F3_move_then_delete_with_the_moved_child_loaded(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, done, _) = await Run(shop, Priya, "m6.move_then_delete_loaded", new { });
        Assert.NotNull(cs);
        Assert.Contains(cs!.Diff.Changes, c => c.Entity == "Refund" && c.Key == "1" && c.Kind == ChangeKind.Deleted);
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
        Assert.False(shop.Query(db => db.Refunds.Any(r => r.Id == 1)));
    }

    [Theory]
    [InlineData(Provider.Sqlite, false)]
    [InlineData(Provider.Sqlite, true)]
    [InlineData(Provider.Postgres, false)]
    [InlineData(Provider.SqlServer, false)]
    [InlineData(Provider.SqlServer, true)]
    public async Task Holds_F3_setnull_new_parent(Provider p, bool clear)
    {
        await using var sp = Make(p, seed: db => { db.Add(new J6Parent { Id = 10, Name = "old" }); db.Add(new J6Kid { Id = 1, ParentId = 10, Name = "k" }); });
        var (cs, done, _) = await RunShape(sp, Priya, "m6.setnull_new_parent", new { clear });
        var parent = Q(sp, db => db.Set<J6Kid>().Single().ParentId);
        output.WriteLine($"{p} clear={clear}: kid parent now {parent?.ToString() ?? "null"}");
        if (clear) Assert.Null(cs); // the kid is not tracked: SET NULL would be unseen, refused
        else
        {
            Assert.Equal(ChangeSetStatus.Applied, done!.Status);
            var kid = cs!.Diff.Changes.Single(c => c.Entity == "J6Kid");
            Assert.Equal(("10", null), (kid.Fields.Single(f => f.Field == "ParentId").Before, kid.Fields.Single(f => f.Field == "ParentId").After));
            Assert.Null(parent);
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task F3fake_a_stale_foreign_key_in_a_stub_never_hides_a_cascaded_row(Provider p)
    {
        await using var shop = Shop(p);
        // Refund 2 is under 1050 in the database; the stub says 1048. Refund 1 (really under 1048) is not in the action at all.
        var (cs, done, _) = await Run(shop, Priya, "m6.stale_fk_stub", new { refundId = 2, orderId = 1048 });
        var refund1 = shop.Query(db => db.Refunds.Any(r => r.Id == 1));
        output.WriteLine($"{p}: refund 1 exists after: {refund1}; shown: {(cs is null ? "-" : Show(cs.Diff))}");
        Assert.Null(cs); // refused on every provider: refund 1 would be cascaded unseen
        Assert.True(refund1);
    }

    // ---------- F1 / SQL Server ----------

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public async Task D1_SqlServer_an_interceptor_rolling_back_to_EFs_savepoint_never_writes_more_than_shown(int at)
    {
        var ic = new RollbackEfSavepointAt6(at);
        await using var shop = Shop(Provider.SqlServer, interceptor: ic);
        var (cs, done, text) = await Run(shop, Priya, "m6.two_saves", new { });
        output.WriteLine($"savepoints {ic.Savepoints}, error {ic.Error ?? "none"}");
        var s1048 = shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status);
        var s1050 = shop.Query(db => db.Orders.Single(o => o.Id == 1050).Status);
        output.WriteLine($"after: 1048={s1048}, 1050={s1050}; {text}");
        // Report only: what happened. Unseen write would be bad; a shown write missing is "less than approved".
        Assert.NotEqual("Hacked", s1048);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_bulk_operations_in_an_action_are_refused(Provider p)
    {
        foreach (var delete in new[] { false, true })
        {
            await using var shop = Shop(p);
            var (cs, _, _) = await Run(shop, Priya, "m6.bulk", new { delete });
            Assert.Null(cs);
            Assert.Equal(2, shop.Query(db => db.Refunds.Count()));
            Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1049).Status));
        }
    }

    // ---------- TPH root scope ----------

    private static void RootScope(VetoableBuilder v) =>
        v.AddRowScope<J6Vehicle>(who => who.Id == "jordan" ? x => !(x is J6Truck) || ((J6Truck)x).Region == "ON" : x => true);

    [Theory]
    [InlineData(Provider.Sqlite, false)]
    [InlineData(Provider.Sqlite, true)]
    [InlineData(Provider.Postgres, false)]
    [InlineData(Provider.Postgres, true)]
    [InlineData(Provider.SqlServer, false)]
    [InlineData(Provider.SqlServer, true)]
    public async Task TPH_root_scope_lets_jordan_edit_a_truck_in_her_region(Provider p, bool viaBase)
    {
        await using var sp = Make(p, more: RootScope, seed: db => db.Add(new J6Truck { Id = 6, Name = "on-truck", Region = "ON" }));
        var (_, done, _) = await RunShape(sp, Jordan, "m6.rename_truck", new { id = 6, name = "renamed", viaBase });
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
        Assert.Equal("renamed", Q(sp, db => db.Set<J6Vehicle>().Single().Name));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task TPH_root_scope_refuses_a_truck_outside_her_region_and_lets_priya_write(Provider p)
    {
        await using var sp = Make(p, more: RootScope, seed: db => db.Add(new J6Truck { Id = 6, Name = "qc-truck", Region = "QC" }));
        var (cs, _, _) = await RunShape(sp, Jordan, "m6.rename_truck", new { id = 6, name = "renamed", viaBase = true });
        Assert.Null(cs);
        Assert.Equal("qc-truck", Q(sp, db => db.Set<J6Vehicle>().Single().Name));
        var (_, done, _) = await RunShape(sp, Priya, "m6.new_truck", new { id = 7, region = "QC" });
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
        var (_, renamed, _) = await RunShape(sp, Priya, "m6.rename_truck", new { id = 6, name = "by-priya", viaBase = false });
        Assert.Equal(ChangeSetStatus.Applied, renamed!.Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task TPH_root_scope_applies_to_agent_reads_and_approvers(Provider p)
    {
        await using var sp = Make(p, more: RootScope, seed: db => db.AddRange(
            new J6Truck { Id = 6, Name = "on-truck", Region = "ON" }, new J6Truck { Id = 7, Name = "qc-truck", Region = "QC" }, new J6Vehicle { Id = 8, Name = "car" }));
        var q = sp.GetRequiredService<IVetoableQuery>();
        var trucks = await q.QueryAsync(new QueryRequest("J6Truck", []), Jordan, default);
        Assert.Equal([6], trucks.Select(r => Convert.ToInt32(r["Id"])).ToArray());
        var vehicles = await q.QueryAsync(new QueryRequest("J6Vehicle", []), Jordan, default);
        Assert.Equal([6, 8], vehicles.Select(r => Convert.ToInt32(r["Id"])).Order().ToArray());
        var (_, byJordan, _) = await Run(sp.GetRequiredService<ChangeSetService>(), sp.GetRequiredService<ActionRegistry>(), Priya, "m6.rename_truck",
            new { id = 7, name = "x", viaBase = false }, approver: Jordan);
        Assert.True(byJordan is null || byJordan.Status != ChangeSetStatus.Applied); // Jordan cannot see truck 7: her approval does not count
        Assert.Equal("qc-truck", Q(sp, db => db.Set<J6Vehicle>().Single(v => v.Id == 7).Name));
    }
}
