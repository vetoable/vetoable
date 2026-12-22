using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Xunit.Abstractions;

namespace Vetoable.Matrix.Tests;

// Final review 7 (break tests of the architect, kept): F3-mod, TPC row writes, composite FKs, root scope on TPT/TPC, F2-del, cascade cost.
// "Probe_" tests only measure and report.

public sealed class Final7ShopActions(ShopDb db)
{
    /// <summary>F3-mod: a dependent stub with a stale FK is MODIFIED (another column), its FK is not written; the principal is deleted.</summary>
    [AgentAction("m7.stale_fk_modified")]
    public async Task StaleFkModified(int refundId, int staleOrderId, int deleteOrderId, CancellationToken ct)
    {
        var r = new Refund { Id = refundId, OrderId = staleOrderId }; // stale DTO: in the database it belongs to deleteOrderId
        db.Attach(r);
        r.Reason = "note";
        db.Entry(r).Property(x => x.Reason).IsModified = true; // only Reason is written
        db.Remove(new Order { Id = deleteOrderId });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Deletes an order and only the first of its refunds.</summary>
    [AgentAction("m7.delete_order_first_refund")]
    public async Task DeleteOrderFirstRefund(int orderId, CancellationToken ct)
    {
        var first = await db.Refunds.Where(r => r.OrderId == orderId).OrderBy(r => r.Id).FirstAsync(ct);
        db.Remove(first);
        db.Remove(new Order { Id = orderId });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Deletes every order from 5000 with its refunds loaded, except the refunds of one order.</summary>
    [AgentAction("m7.delete_all_but_one_loaded")]
    public async Task DeleteAllButOneLoaded(int notLoaded, CancellationToken ct)
    {
        foreach (var o in await db.Orders.Where(x => x.Id >= 5000).ToListAsync(ct)) db.Remove(o);
        foreach (var r in await db.Refunds.Where(x => x.OrderId >= 5000 && x.OrderId != notLoaded).ToListAsync(ct)) db.Remove(r);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Performance: delete every order with its refunds loaded.</summary>
    [AgentAction("m7.delete_all_loaded")]
    public async Task DeleteAllLoaded(CancellationToken ct)
    {
        foreach (var o in await db.Orders.Include(x => x.Refunds).Where(x => x.Id >= 5000).ToListAsync(ct)) db.Remove(o);
        await db.SaveChangesAsync(ct);
    }
}

public sealed class CountCommands : DbCommandInterceptor
{
    public int Count;
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { Interlocked.Increment(ref Count); return ValueTask.FromResult(r); }
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r) { Interlocked.Increment(ref Count); return r; }
}

// ---- shapes ----
public sealed class J7Parent { public int Id { get; set; } public string Name { get; set; } = ""; }
public sealed class J7Kid { public int Id { get; set; } public int? ParentId { get; set; } public string Name { get; set; } = ""; }
public sealed class J7Cp { public int A { get; set; } public int B { get; set; } public string Name { get; set; } = ""; }
public sealed class J7Ci { public int Id { get; set; } public int CpA { get; set; } public int CpB { get; set; } public string Name { get; set; } = ""; }
public class J7Animal { public int Id { get; set; } public string Name { get; set; } = ""; public List<J7Mark> Marks { get; set; } = new(); }
public sealed class J7Dog : J7Animal { public string Region { get; set; } = "ON"; }
public sealed class J7Mark { public int Id { get; set; } public int AnimalId { get; set; } public string Owner { get; set; } = ""; }
public sealed class J7Bone { public int Id { get; set; } public int DogId { get; set; } public string Name { get; set; } = ""; public J7Dog? Dog { get; set; } }
public class J7Asset { public int Id { get; set; } public string Name { get; set; } = ""; }
public sealed class J7Car : J7Asset { public string Region { get; set; } = "ON"; }
public sealed class J7Gadget { public int Id { get; set; } public string Name { get; set; } = ""; public J7Loc Loc { get; set; } = new(); }
public sealed class J7Loc { public string City { get; set; } = "init-city"; }
public sealed class J7Blog { public int Id { get; set; } public string Title { get; set; } = ""; public J7Addr? Addr { get; set; } }
public sealed class J7Addr { public string Street { get; set; } = "init-street"; }

public sealed class J7Db(DbContextOptions<J7Db> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        foreach (var t in new[] { typeof(J7Parent), typeof(J7Kid), typeof(J7Ci), typeof(J7Animal), typeof(J7Mark), typeof(J7Bone), typeof(J7Asset), typeof(J7Gadget), typeof(J7Blog) })
            b.Entity(t).Property("Id").ValueGeneratedNever();
        b.Entity<J7Kid>().HasOne<J7Parent>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<J7Cp>().HasKey(x => new { x.A, x.B });
        b.Entity<J7Ci>().HasOne<J7Cp>().WithMany().HasForeignKey(x => new { x.CpA, x.CpB }).OnDelete(DeleteBehavior.Cascade);
        b.Entity<J7Animal>().UseTptMappingStrategy();
        b.Entity<J7Dog>().ToTable("J7Dogs");
        b.Entity<J7Mark>().HasOne<J7Animal>().WithMany(a => a.Marks).HasForeignKey(m => m.AnimalId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<J7Bone>().HasOne(x => x.Dog).WithMany().HasForeignKey(x => x.DogId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<J7Asset>().UseTpcMappingStrategy();
        b.Entity<J7Car>();
        b.Entity<J7Gadget>().ComplexProperty(x => x.Loc);
        b.Entity<J7Blog>().OwnsOne(x => x.Addr);
        b.AddVetoable();
    }
}

public sealed class J7Actions(J7Db db)
{
    [AgentAction("m7.kid_stale_setnull")]
    public async Task KidStaleSetNull(CancellationToken ct)
    {
        var k = new J7Kid { Id = 1, ParentId = null }; // stale: in the database it is under parent 10
        db.Attach(k);
        k.Name = "renamed";
        db.Entry(k).Property(x => x.Name).IsModified = true;
        db.Remove(new J7Parent { Id = 10 });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m7.composite_merge")]
    public async Task CompositeMerge(CancellationToken ct)
    {
        foreach (var c in await db.Set<J7Ci>().Where(x => x.CpA == 1 && x.CpB == 1).ToListAsync(ct)) { c.CpB = 2; }
        db.Remove(await db.Set<J7Cp>().SingleAsync(x => x.A == 1 && x.B == 1, ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Composite stale FK, one component right: the stub of child 2 (really under (1,2)) claims (1,1).</summary>
    [AgentAction("m7.composite_stale")]
    public async Task CompositeStale(CancellationToken ct)
    {
        var s = new J7Ci { Id = 2, CpA = 1, CpB = 1 };
        db.Attach(s);
        db.Remove(s);
        db.Remove(new J7Cp { A = 1, B = 1 });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m7.rename_animal")]
    public async Task RenameAnimal(int id, bool viaBase, string name, CancellationToken ct)
    {
        J7Animal a = viaBase ? await db.Set<J7Animal>().SingleAsync(x => x.Id == id, ct) : await db.Set<J7Dog>().SingleAsync(x => x.Id == id, ct);
        a.Name = name;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m7.rename_car")]
    public async Task RenameCar(int id, CancellationToken ct)
    {
        (await db.Set<J7Car>().SingleAsync(x => x.Id == id, ct)).Name = "renamed";
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m7.new_car")]
    public async Task NewCar(int id, string region, CancellationToken ct)
    {
        db.Add(new J7Car { Id = id, Name = "n", Region = region });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m7.rename_bone")]
    public async Task RenameBone(int id, CancellationToken ct)
    {
        (await db.Set<J7Bone>().SingleAsync(x => x.Id == id, ct)).Name = "renamed";
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m7.dog_edit_then_delete")]
    public async Task DogEditThenDelete(int id, CancellationToken ct)
    {
        var s = new J7Dog { Id = id };
        db.Attach(s);
        s.Name = "edited";
        db.Entry(s).Property(x => x.Name).IsModified = true;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        db.Remove(new J7Dog { Id = id });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m7.gadget_edit_then_delete")]
    public async Task GadgetEditThenDelete(int id, CancellationToken ct)
    {
        var s = new J7Gadget { Id = id };
        db.Attach(s);
        s.Loc.City = "Lviv";
        db.Entry(s).ComplexProperty(x => x.Loc).Property(x => x.City).IsModified = true;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        db.Remove(new J7Gadget { Id = id });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("m7.blog_edit_then_delete")]
    public async Task BlogEditThenDelete(int id, CancellationToken ct)
    {
        var a = await db.Set<J7Blog>().SingleAsync(x => x.Id == id, ct);
        a.Addr!.Street = "Side";
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        db.Remove(await db.Set<J7Blog>().SingleAsync(x => x.Id == id, ct));
        await db.SaveChangesAsync(ct);
    }
}

[Collection("db")]
public class Final7Tests(Databases dbs, ITestOutputHelper output)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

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

    private Shop Shop(Provider p, IInterceptor? interceptor = null) =>
        new(true, useDatabase: dbs.Fresh(p), interceptor: interceptor,
            extra: s => s.AddScoped<Final7ShopActions>(), configureVetoable: v => v.AddActions<Final7ShopActions>());

    // ---------- F3-mod: a stale FK on a Modified stub whose FK is not written ----------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_F3mod_a_modified_stub_with_a_stale_fk_never_hides_a_cascade(Provider p)
    {
        await using var shop = Shop(p);
        shop.Query(db => { db.Refunds.Add(new Refund { OrderId = 1048, Amount = 2m, Reason = "seed" }); return db.SaveChanges(); }); // Refund 1 under 1048
        var (cs, done, text) = await Run(shop.Vetoable, shop.Actions, Priya, "m7.stale_fk_modified", new { refundId = 1, staleOrderId = 1049, deleteOrderId = 1048 });
        var refund1 = shop.Query(db => db.Refunds.Any(r => r.Id == 1));
        output.WriteLine($"{p}: refund 1 exists after: {refund1}");
        Assert.True(cs is null || done?.Status != ChangeSetStatus.Applied || refund1, $"{p}: Refund 1 cascaded unseen: {text}");
    }

    private ServiceProvider Make(Provider p, Action<VetoableBuilder>? more = null, Action<J7Db>? seed = null)
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddDbContext<J7Db>(o => use(o));
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddScoped<J7Actions>();
        s.AddVetoable<J7Db>(v => { v.AddActions<J7Actions>(); more?.Invoke(v); });
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<J7Db>();
        db.Database.EnsureCreated();
        seed?.Invoke(db);
        db.SaveChanges();
        return sp;
    }

    private Task<(ChangeSet? Cs, ChangeSet? Done, string Text)> RunShape(ServiceProvider sp, Principal author, string action, object args, Principal? approver = null) =>
        Run(sp.GetRequiredService<ChangeSetService>(), sp.GetRequiredService<ActionRegistry>(), author, action, args, approver);

    private static T Q<T>(ServiceProvider sp, Func<J7Db, T> f) { using var s = sp.CreateScope(); return f(s.ServiceProvider.GetRequiredService<J7Db>()); }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_F3mod_setnull_a_stale_null_fk_stub_never_hides_a_set_null(Provider p)
    {
        await using var sp = Make(p, seed: db => { db.Add(new J7Parent { Id = 10, Name = "p" }); db.Add(new J7Kid { Id = 1, ParentId = 10, Name = "k" }); });
        var (cs, done, text) = await RunShape(sp, Priya, "m7.kid_stale_setnull", new { });
        var parent = Q(sp, db => db.Set<J7Kid>().Single().ParentId);
        output.WriteLine($"{p}: kid parent after: {parent?.ToString() ?? "null"}");
        Assert.True(cs is null || done?.Status != ChangeSetStatus.Applied || parent == 10
                    || cs.Diff.Changes.Any(c => c.Entity == "J7Kid" && c.Fields.Any(f => f.Field == "ParentId")), $"{p}: SET NULL unseen: {text}");
    }

    // ---------- composite foreign keys ----------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_composite_merge_applies(Provider p)
    {
        await using var sp = Make(p, seed: db => { db.Add(new J7Cp { A = 1, B = 1 }); db.Add(new J7Cp { A = 1, B = 2 }); db.Add(new J7Ci { Id = 1, CpA = 1, CpB = 1 }); });
        var (_, done, _) = await RunShape(sp, Priya, "m7.composite_merge", new { });
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
        Assert.Equal(2, Q(sp, db => db.Set<J7Ci>().Single().CpB));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_composite_stale_fk_with_one_matching_component_is_refused(Provider p)
    {
        await using var sp = Make(p, seed: db =>
        {
            db.Add(new J7Cp { A = 1, B = 1 }); db.Add(new J7Cp { A = 1, B = 2 });
            db.Add(new J7Ci { Id = 1, CpA = 1, CpB = 1 }); db.Add(new J7Ci { Id = 2, CpA = 1, CpB = 2 });
        });
        var (cs, _, _) = await RunShape(sp, Priya, "m7.composite_stale", new { });
        Assert.Null(cs);
        Assert.Equal(2, Q(sp, db => db.Set<J7Ci>().Count()));
    }

    // ---------- root scope on TPT / TPC, closures, nested lambdas, AddVia under a derived type ----------

    private static void Scopes(VetoableBuilder v)
    {
        v.AddRowScope<J7Animal>(who =>
        {
            if (who.Id != "jordan") return x => true;
            var me = who.Id; var region = "ON"; // closures
            return x => !(x is J7Dog) || ((J7Dog)x).Region == region && x.Marks.Any(m => m.Owner == me && m.AnimalId == x.Id); // nested lambda uses x
        });
        v.AddRowScope<J7Mark>(_ => m => true);
        v.AddRowScope<J7Bone, J7Dog>(b => b.Dog);
        v.AddRowScope<J7Asset>(who => who.Id == "jordan" ? x => !(x is J7Car) || ((J7Car)x).Region == "ON" : x => true);
    }

    private static void SeedScoped(J7Db db)
    {
        db.AddRange(new J7Dog { Id = 1, Name = "on-marked", Region = "ON" }, new J7Dog { Id = 2, Name = "on-unmarked", Region = "ON" },
            new J7Dog { Id = 3, Name = "qc", Region = "QC" }, new J7Animal { Id = 4, Name = "cat" });
        db.AddRange(new J7Mark { Id = 1, AnimalId = 1, Owner = "jordan" }, new J7Mark { Id = 2, AnimalId = 3, Owner = "jordan" });
        db.AddRange(new J7Bone { Id = 1, DogId = 1, Name = "b1" }, new J7Bone { Id = 2, DogId = 3, Name = "b3" });
        db.AddRange(new J7Car { Id = 1, Name = "on-car", Region = "ON" }, new J7Car { Id = 2, Name = "qc-car", Region = "QC" }, new J7Asset { Id = 3, Name = "asset" });
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_root_scope_TPT_with_closure_and_nested_lambda(Provider p)
    {
        await using var sp = Make(p, Scopes, SeedScoped);
        foreach (var viaBase in new[] { false, true })
        {
            var (_, ok, _) = await RunShape(sp, Jordan, "m7.rename_animal", new { id = 1, viaBase, name = "n" + viaBase });
            Assert.Equal(ChangeSetStatus.Applied, ok!.Status);
        }
        var (no2, _, _) = await RunShape(sp, Jordan, "m7.rename_animal", new { id = 2, viaBase = true, name = "x" });
        Assert.Null(no2); // not marked by her
        var (no3, _, _) = await RunShape(sp, Jordan, "m7.rename_animal", new { id = 3, viaBase = false, name = "x" });
        Assert.Null(no3); // QC
        var q = sp.GetRequiredService<IVetoableQuery>();
        Assert.Equal(new[] { 1 }, (await q.QueryAsync(new QueryRequest("J7Dog", []), Jordan, default)).Select(r => Convert.ToInt32(r["Id"])).ToArray());
        Assert.Equal(new[] { 1, 4 }, (await q.QueryAsync(new QueryRequest("J7Animal", []), Jordan, default)).Select(r => Convert.ToInt32(r["Id"])).Order().ToArray());
        var (_, byJordan, _) = await RunShape(sp, Priya, "m7.rename_animal", new { id = 3, viaBase = false, name = "y" }, approver: Jordan);
        Assert.True(byJordan is null || byJordan.Status != ChangeSetStatus.Applied);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_TPC_concrete_root_update_of_a_derived_row_applies_unscoped(Provider p)
    {
        await using var sp = Make(p, seed: SeedScoped);
        var (cs, ok, text) = await RunShape(sp, Priya, "m7.rename_car", new { id = 2 });
        Assert.True(ok?.Status == ChangeSetStatus.Applied, $"{p}: {text}");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_root_scope_TPC(Provider p)
    {
        await using var sp = Make(p, Scopes, SeedScoped);
        var (_, ok, _) = await RunShape(sp, Jordan, "m7.rename_car", new { id = 1 });
        Assert.Equal(ChangeSetStatus.Applied, ok!.Status);
        var (no, _, _) = await RunShape(sp, Jordan, "m7.rename_car", new { id = 2 });
        Assert.Null(no);
        var (noNew, _, _) = await RunShape(sp, Jordan, "m7.new_car", new { id = 9, region = "QC" });
        Assert.Null(noNew);
        var (_, priyaNew, _) = await RunShape(sp, Priya, "m7.new_car", new { id = 10, region = "QC" });
        Assert.Equal(ChangeSetStatus.Applied, priyaNew!.Status);
        var q = sp.GetRequiredService<IVetoableQuery>();
        Assert.Equal(new[] { 1 }, (await q.QueryAsync(new QueryRequest("J7Car", []), Jordan, default)).Select(r => Convert.ToInt32(r["Id"])).ToArray());
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_AddVia_child_of_a_derived_type_under_a_root_scope(Provider p)
    {
        await using var sp = Make(p, Scopes, SeedScoped);
        var (_, ok, _) = await RunShape(sp, Jordan, "m7.rename_bone", new { id = 1 });
        Assert.Equal(ChangeSetStatus.Applied, ok!.Status);
        var (no, _, _) = await RunShape(sp, Jordan, "m7.rename_bone", new { id = 2 });
        Assert.Null(no);
        var q = sp.GetRequiredService<IVetoableQuery>();
        Assert.Equal(new[] { 1 }, (await q.QueryAsync(new QueryRequest("J7Bone", []), Jordan, default)).Select(r => Convert.ToInt32(r["Id"])).ToArray());
    }

    // ---------- F2-del on TPT, complex, owned ----------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_F2del_TPT_before_from_the_database(Provider p)
    {
        await using var sp = Make(p, seed: db => db.Add(new J7Dog { Id = 5, Name = "rex", Region = "QC" }));
        var (cs, done, _) = await RunShape(sp, Priya, "m7.dog_edit_then_delete", new { id = 5 });
        var row = cs!.Diff.Changes.Single(c => c.Entity == "J7Dog");
        Assert.Equal(ChangeKind.Deleted, row.Kind);
        Assert.Equal("QC", row.Fields.Single(f => f.Field == "Region").Before);
        Assert.Equal("rex", row.Fields.Single(f => f.Field == "Name").Before);
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_F2del_complex_before_from_the_database(Provider p)
    {
        await using var sp = Make(p, seed: db => db.Add(new J7Gadget { Id = 1, Name = "g", Loc = new J7Loc { City = "Kyiv" } }));
        var (cs, done, _) = await RunShape(sp, Priya, "m7.gadget_edit_then_delete", new { id = 1 });
        var row = cs!.Diff.Changes.Single();
        Assert.Equal(ChangeKind.Deleted, row.Kind);
        Assert.Equal("Kyiv", row.Fields.Single(f => f.Field == "Loc.City").Before);
        Assert.Equal("g", row.Fields.Single(f => f.Field == "Name").Before);
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_F2del_owned_shows_the_delete(Provider p)
    {
        await using var sp = Make(p, seed: db => db.Add(new J7Blog { Id = 1, Title = "T", Addr = new J7Addr { Street = "Main" } }));
        var (cs, done, text) = await RunShape(sp, Priya, "m7.blog_edit_then_delete", new { id = 1 });
        Assert.NotNull(cs);
        Assert.Contains(cs!.Diff.Changes, c => c.Entity == "J7Blog" && c.Kind == ChangeKind.Deleted && c.Fields.Any(f => f.Field == "Title" && f.Before == "T"));
        var street = cs.Diff.Changes.SelectMany(c => c.Fields).Where(f => f.Field == "Street").ToList();
        Assert.All(street, f => Assert.Equal("Main", f.Before)); // never the initializer
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
    }

    // ---------- every dependent in the database is checked, not only the first (final review 7 tests) ----------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_second_dependent_that_is_not_loaded_refuses_the_delete(Provider p)
    {
        await using var shop = Shop(p);
        shop.Query(db => { db.Refunds.Add(new Refund { OrderId = 1048, Amount = 1m, Reason = "a" }); db.Refunds.Add(new Refund { OrderId = 1048, Amount = 1m, Reason = "b" }); return db.SaveChanges(); });
        var (cs, _, _) = await Run(shop.Vetoable, shop.Actions, Priya, "m7.delete_order_first_refund", new { orderId = 1048 });
        Assert.Null(cs);
        Assert.Equal(2, shop.Query(db => db.Refunds.Count()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_dependent_past_the_first_query_chunk_refuses_the_delete(Provider p)
    {
        await using var shop = Shop(p);
        shop.Query(db =>
        {
            for (var i = 0; i < 150; i++) db.Orders.Add(new Order { Id = 5000 + i, Customer = "c", Refunds = { new Refund { Amount = 1m, Reason = "r" } } });
            return db.SaveChanges();
        });
        var (cs, _, _) = await Run(shop.Vetoable, shop.Actions, Priya, "m7.delete_all_but_one_loaded", new { notLoaded = 5149 });
        Assert.Null(cs);
        var (all, done, _) = await Run(shop.Vetoable, shop.Actions, Priya, "m7.delete_all_but_one_loaded", new { notLoaded = -1 });
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
        Assert.Equal(0, shop.Query(db => db.Refunds.Count(r => r.OrderId >= 5000)));
    }

    // ---------- performance of the cascade count ----------

    [Theory]
    [InlineData(Provider.Sqlite, 10, 10)]
    [InlineData(Provider.Sqlite, 20, 20)]
    [InlineData(Provider.SqlServer, 10, 10)]
    [InlineData(Provider.SqlServer, 20, 20)]
    public async Task Cascade_count_is_one_query_per_foreign_key_not_per_row_pair(Provider p, int orders, int refundsEach)
    {
        var count = new CountCommands();
        await using var shop = Shop(p, count);
        shop.Query(db =>
        {
            for (var i = 0; i < orders; i++)
            {
                var o = new Order { Id = 5000 + i, Customer = "c" + i };
                for (var j = 0; j < refundsEach; j++) o.Refunds.Add(new Refund { Amount = 1m, Reason = "r" });
                db.Orders.Add(o);
            }
            return db.SaveChanges();
        });
        var before = count.Count;
        var sw = Stopwatch.StartNew();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("m7.delete_all_loaded", new { }), Priya, InitiatorKind.Human);
        sw.Stop();
        var reads = count.Count - before;
        var rows = cs.Diff.Changes.Count;
        output.WriteLine($"PERF {p} {orders}x{refundsEach}: rows {rows}, reader commands {reads}, propose {sw.ElapsedMilliseconds} ms");
        Assert.Equal(orders * (1 + refundsEach), rows);
        // Linear in the rows of the change (before-values and the stored-value check read once per row); the cascade check
        // adds one query per foreign key, not one per (deleted row x dependent) as before final review 7 (20x20: 8454 reads).
        // The record index (ADR 0016 §1) adds one insert per record; SQLite runs every insert as a reader command, one by one.
        var index = p == Provider.Sqlite ? rows : 0;
        Assert.True(reads <= 2 * rows + index + 20, $"PERF {p} {orders}x{refundsEach}: {reads} reader commands for {rows} rows");
    }
}
