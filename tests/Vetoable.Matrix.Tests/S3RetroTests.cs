using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

// Sprint 3 retro break tests (undo, ADR 0009). A red Holds_ is a hole; Probe_ only measures.

public sealed class S3Actions(ShopDb db)
{
    [AgentAction("s3.open_order")]
    public async Task Open(int orderId, CancellationToken ct)
    {
        db.Orders.Add(new Order { Id = orderId, Customer = "Zoe", Paid = 50m });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>A host that declares the built-in revert as an action's compensation (its argument is a ChangeSet id).</summary>
public sealed class S3UndoIsRevert(ShopDb db)
{
    [AgentAction("s3.mark", Undo = RevertAction.Name)]
    public async Task Mark(Guid changeSetId, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == 1049, ct)).Region = "BC";
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Like AspNetCoreAuthorizer: the approve right is looked up by the ChangeSet's action name (vetoable:approve:{action}, else vetoable:approve).</summary>
public sealed class S3ByAction : IVetoableAuthorizer
{
    public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(
        cs.Action.ActionName == BuiltInActionNames.UpdateFields ? p.Id is "fin1" or "fin2" : p.Id is "mgr1" or "mgr2");
}

[Collection("db")]
public class S3BreakTests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private Shop Shop(Provider p) => new(true, useDatabase: dbs.Fresh(p),
        extra: s => { s.AddScoped<UndoActions>(); s.AddScoped<S3Actions>(); },
        configureVetoable: v => { v.AddActions<UndoActions>(); v.AddActions<S3Actions>(); });

    private static async Task<ChangeSet> Apply(Shop shop, string action, object args, Principal? a1 = null, Principal? a2 = null)
    {
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call(action, args), Jordan, InitiatorKind.Human);
        var done = await shop.Vetoable.ApproveAsync(cs.Id, a1 ?? Priya);
        if (done.Status == ChangeSetStatus.Pending) done = await shop.Vetoable.ApproveAsync(cs.Id, a2 ?? Marcus);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{action}: {done.Status} {done.StatusReason}");
        return done;
    }

    private static string Show(Diff d) => string.Join("; ", d.Changes.Select(c => $"{c.Kind} {c.Entity} {c.Key}"));

    // ---- 1. A revert of an added row cascades over rows added later by someone else ----

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_a_revert_never_deletes_rows_someone_added_after_the_original(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, "s3.open_order", new { orderId = 2001 });
        // Later, someone else records a refund against the new order (outside the original change).
        shop.Query(db => { db.Refunds.Add(new Refund { OrderId = 2001, Amount = 5m, Reason = "later, by someone else" }); return db.SaveChanges(); });

        ChangeSet? revert = null;
        try { revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya); }
        catch (VetoableException) { /* refused: holds */ }
        Assert.True(revert is null, $"the revert was proposed and would write: {(revert is null ? "" : Show(revert.Diff))}");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_a_revert_never_deletes_a_row_whose_empty_field_was_filled_since(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, "s3.open_order", new { orderId = 2002 }); // InternalNote stays null: not in the diff
        shop.Query(db => { db.Orders.Single(o => o.Id == 2002).InternalNote = "VIP: call before shipping"; return db.SaveChanges(); });
        ChangeSet? revert = null;
        try { revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Priya); }
        catch (VetoableException) { }
        Assert.True(revert is null, $"proposed: {(revert is null ? "" : string.Join(", ", revert.Diff.Changes.SelectMany(c => c.Fields).Select(f => $"{f.Field}: {f.Before} -> {f.After}")))}");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_a_revert_runs_in_the_reverters_row_scope(Provider p)
    {
        // priya sees only QC orders; the original changed ON order 1048. ADR 0009 §2: "the revert runs as the person".
        await using var shop = new Shop(true, useDatabase: dbs.Fresh(p),
            configureVetoable: v => v.AddRowScope<Order>(who => who.Id == "priya" ? o => o.Region == "QC" : o => true));
        var original = await Apply(shop, BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new { Status = "Lost" } }, Marcus, Principal.Human("sam"));
        var ex = await Record.ExceptionAsync(() => shop.Vetoable.ProposeRevertAsync(original.Id, Priya));
        Assert.True(ex is VetoableException, $"{ex?.GetType().Name}: {ex?.Message}");
        Assert.Equal("Lost", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }

    // ---- 2. Who approves a revert: the right over the revert action, not over the original ----

    [Fact]
    public async Task Holds_a_revert_is_approved_only_by_people_who_may_approve_the_original()
    {
        var auth = new S3ByAction();
        await using var shop = new Shop(true, extra: s => s.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(auth)));
        var original = await Apply(shop, BuiltInActionNames.UpdateFields,
            new { entity = "Order", key = "1048", fields = new { Status = "Lost" } }, Principal.Human("fin1"), Principal.Human("fin2"));
        var revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Principal.Human("fin2")); // fin2 may approve the original
        ChangeSet? done = null;
        try { done = await shop.Vetoable.ApproveAsync(revert.Id, Principal.Human("mgr1")); } // mgr1 may NOT approve the original
        catch (VetoableForbiddenException) { }
        Assert.True(done is null, $"mgr1, who may not approve {BuiltInActionNames.UpdateFields}, approved its revert: {done?.Status}; Order 1048 is now "
            + shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }

    [Fact]
    public async Task Holds_people_who_may_approve_the_original_may_approve_its_revert()
    {
        var auth = new S3ByAction();
        await using var shop = new Shop(true, extra: s => s.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(auth)));
        var original = await Apply(shop, BuiltInActionNames.UpdateFields,
            new { entity = "Order", key = "1048", fields = new { Status = "Lost" } }, Principal.Human("fin1"), Principal.Human("fin2"));
        var revert = await shop.Vetoable.ProposeRevertAsync(original.Id, Principal.Human("fin2"));
        var done = await shop.Vetoable.ApproveAsync(revert.Id, Principal.Human("fin1"));
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
    }

    // ---- 3. Undo = "vetoable.revert": the original's argument becomes the ChangeSet to invert ----

    [Fact]
    public void Holds_an_undo_that_names_the_built_in_revert_is_refused_at_startup()
    {
        Exception? ex = null;
        try { new Shop(true, extra: s => s.AddScoped<S3UndoIsRevert>(), configureVetoable: v => v.AddActions<S3UndoIsRevert>()).DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        catch (InvalidOperationException e) { ex = e; }
        Assert.NotNull(ex);
    }

    [Fact]
    public void Holds_undo_named_revert_is_refused_at_startup()
    {
        // Its arguments would choose which change to invert, without rights over it (retro S3-3).
        var ex = Assert.Throws<InvalidOperationException>(() => new ActionRegistry([typeof(S3UndoIsRevert)]));
        Assert.Contains("Undo", ex.Message);
    }

    // ---- 4. A revert that cannot run says why ----

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_a_deleted_row_whose_key_was_taken_again_is_refused_with_a_reason(Provider p)
    {
        await using var shop = Shop(p);
        var original = await Apply(shop, "u.delete_order", new { orderId = 1049 });
        shop.Query(db => { db.Orders.Add(new Order { Id = 1049, Customer = "Someone new", Paid = 1m }); return db.SaveChanges(); });
        var ex = await Record.ExceptionAsync(() => shop.Vetoable.ProposeRevertAsync(original.Id, Priya));
        Assert.True(ex is VetoableException, $"{ex?.GetType().FullName}: {ex?.Message}");
        Assert.Equal("Someone new", shop.Query(db => db.Orders.Single(o => o.Id == 1049).Customer));
    }

    // ---- 5. Shapes: converters, nullable, enums, DateTime kinds, decimal, owned, TPH ----

    private sealed class Host : IAsyncDisposable
    {
        public required ServiceProvider Services;
        public ChangeSetService V => Services.GetRequiredService<ChangeSetService>();
        public ActionRegistry Actions => Services.GetRequiredService<ActionRegistry>();
        public T Query<T>(Func<S3Db, T> f) { using var s = Services.CreateScope(); return f(s.ServiceProvider.GetRequiredService<S3Db>()); }
        public async ValueTask DisposeAsync() { Query(db => db.Database.ForCleanup().EnsureDeleted()); await Services.DisposeAsync(); }
    }

    private Host Make(Provider p)
    {
        var s = new ServiceCollection();
        s.AddDbContext<S3Db>(dbs.Fresh(p));
        s.AddScoped<S3ShapeActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<S3Db>(v => v.AddActions<S3ShapeActions>());
        var h = new Host { Services = s.BuildServiceProvider() };
        h.Query(db =>
        {
            db.Database.EnsureCreated();
            db.Items.Add(S3Db.Seed());
            db.Pets.Add(new S3Cat { Id = 7, Name = "Tom", Lives = 9 });
            db.Owners.Add(new S3Owner { Id = 3, Name = "Ann", Address = new S3Address { City = "Kyiv" } });
            return db.SaveChanges();
        });
        return h;
    }

    private static async Task<ChangeSet> ApplyH(Host h, string action, object args)
    {
        var cs = await h.V.ProposeAsync(h.Actions.Call(action, args), Jordan, InitiatorKind.Human);
        var done = await h.V.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{action}: {done.Status} {done.StatusReason}");
        return done;
    }

    private static async Task RevertH(Host h, ChangeSet original)
    {
        var revert = await h.V.ProposeRevertAsync(original.Id, Priya);
        var done = await h.V.ApproveAsync(revert.Id, Marcus);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"revert: {done.Status} {done.StatusReason}");
    }

    private static string Snapshot(S3Item i) =>
        $"{i.Kind}|{i.Maybe}|{i.AtUtc:O}|{i.AtUtc.Kind}|{i.Wall:O}|{i.At:O}|{i.Price}|{i.Note}|{i.Flag}|{i.Token}|{i.Span}";

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_a_revert_brings_back_every_scalar_shape(Provider p)
    {
        await using var h = Make(p);
        var before = h.Query(db => Snapshot(db.Items.AsNoTracking().Single()));
        var original = await ApplyH(h, "s3.item_edit", new { id = 1 });
        Assert.NotEqual(before, h.Query(db => Snapshot(db.Items.AsNoTracking().Single())));
        await RevertH(h, original);
        Assert.Equal(before, h.Query(db => Snapshot(db.Items.AsNoTracking().Single())));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_a_deleted_row_of_every_scalar_shape_comes_back(Provider p)
    {
        await using var h = Make(p);
        var before = h.Query(db => Snapshot(db.Items.AsNoTracking().Single()));
        var original = await ApplyH(h, "s3.item_delete", new { id = 1 });
        var ex = await Record.ExceptionAsync(() => RevertH(h, original));
        Assert.True(ex is null or VetoableException, $"{ex?.GetType().FullName}: {ex?.Message}");
        if (ex is null) Assert.Equal(before, h.Query(db => Snapshot(db.Items.AsNoTracking().Single())));
        else Assert.Fail($"refused (acceptable only if written as a limit): {ex.Message}");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_an_owned_field_is_taken_back_or_refused_with_a_reason(Provider p)
    {
        await using var h = Make(p);
        var original = await ApplyH(h, "s3.city", new { id = 3, city = "Lviv" });
        var ex = await Record.ExceptionAsync(() => RevertH(h, original));
        Assert.True(ex is null or VetoableException, $"{ex?.GetType().FullName}: {ex?.Message}; diff: {Show(original.AppliedDiff!)} fields {string.Join(",", original.AppliedDiff!.Changes.SelectMany(c => c.Fields).Select(f => f.Field))}");
        if (ex is null) Assert.Equal("Kyiv", h.Query(db => db.Owners.AsNoTracking().Single().Address.City));
        var deleted = await ApplyH(h, "s3.owner_delete", new { id = 3 });
        ex = await Record.ExceptionAsync(() => RevertH(h, deleted));
        Assert.True(ex is null or VetoableException, $"delete: {ex?.GetType().FullName}: {ex?.Message}");
        if (ex is null) Assert.Equal("Kyiv", h.Query(db => db.Owners.AsNoTracking().Single().Address.City));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_a_tph_row_is_taken_back_edit_and_delete(Provider p)
    {
        await using var h = Make(p);
        var edit = await ApplyH(h, "s3.cat_edit", new { id = 7 });
        await RevertH(h, edit);
        Assert.Equal(9, h.Query(db => db.Pets.OfType<S3Cat>().AsNoTracking().Single().Lives));
        var delete = await ApplyH(h, "s3.pet_delete", new { id = 7 });
        await RevertH(h, delete);
        var back = h.Query(db => db.Pets.AsNoTracking().Single());
        Assert.IsType<S3Cat>(back);
        Assert.Equal(("Tom", 9), (back.Name, ((S3Cat)back).Lives));
    }
}

public enum S3Kind { Draft, Live, Gone }
public sealed class S3Address { public string City { get; set; } = ""; }
public sealed class S3Item
{
    public int Id { get; set; }
    public S3Kind Kind { get; set; }
    public S3Kind? Maybe { get; set; }
    public DateTime AtUtc { get; set; }
    public DateTime Wall { get; set; }
    public DateTimeOffset At { get; set; }
    public decimal Price { get; set; }
    public string? Note { get; set; }
    public bool Flag { get; set; }
    public Guid Token { get; set; }
    public TimeSpan? Span { get; set; }
}
public sealed class S3Owner { public int Id { get; set; } public string Name { get; set; } = ""; public S3Address Address { get; set; } = new(); }
public abstract class S3Pet { public int Id { get; set; } public string Name { get; set; } = ""; }
public sealed class S3Cat : S3Pet { public int Lives { get; set; } }
public sealed class S3Dog : S3Pet { public string Breed { get; set; } = ""; }

public sealed class S3Db(DbContextOptions<S3Db> o) : DbContext(o)
{
    public DbSet<S3Item> Items => Set<S3Item>();
    public DbSet<S3Pet> Pets => Set<S3Pet>();
    public DbSet<S3Owner> Owners => Set<S3Owner>();

    public static S3Item Seed() => new()
    {
        Id = 1, Kind = S3Kind.Draft, Maybe = S3Kind.Gone,
        AtUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234560),
        Wall = new DateTime(2026, 1, 2, 9, 0, 0, DateTimeKind.Unspecified),
        At = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
        Price = 10.5m, Note = "n", Flag = true, Token = Guid.Parse("11111111-2222-3333-4444-555555555555"), Span = new TimeSpan(1, 2, 3),
    };

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<S3Item>().Property(i => i.Id).ValueGeneratedNever();
        b.Entity<S3Item>().Property(i => i.Kind).HasConversion<string>();
        b.Entity<S3Item>().Property(i => i.Price).HasPrecision(18, 4);
        b.Entity<S3Owner>().Property(i => i.Id).ValueGeneratedNever();
        b.Entity<S3Owner>().OwnsOne(i => i.Address);
        if (Database.IsNpgsql()) b.Entity<S3Item>().Property(i => i.Wall).HasColumnType("timestamp without time zone");
        b.Entity<S3Pet>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<S3Cat>();
        b.Entity<S3Dog>();
        b.AddVetoable();
    }
}

public sealed class S3ShapeActions(S3Db db)
{
    [AgentAction("s3.item_edit")]
    public async Task Edit(int id, CancellationToken ct)
    {
        var i = await db.Items.SingleAsync(x => x.Id == id, ct);
        i.Kind = S3Kind.Live; i.Maybe = null; i.AtUtc = i.AtUtc.AddDays(1); i.Wall = i.Wall.AddHours(1); i.At = i.At.AddDays(1);
        i.Price = 12.3457m; i.Note = null; i.Flag = !i.Flag; i.Token = Guid.Parse("99999999-2222-3333-4444-555555555555"); i.Span = null;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("s3.item_delete")]
    public async Task Delete(int id, CancellationToken ct) { db.Items.Remove(await db.Items.SingleAsync(x => x.Id == id, ct)); await db.SaveChangesAsync(ct); }

    [AgentAction("s3.city")]
    public async Task City(int id, string city, CancellationToken ct) { (await db.Owners.SingleAsync(x => x.Id == id, ct)).Address.City = city; await db.SaveChangesAsync(ct); }

    [AgentAction("s3.owner_delete")]
    public async Task OwnerDelete(int id, CancellationToken ct) { db.Owners.Remove(await db.Owners.SingleAsync(x => x.Id == id, ct)); await db.SaveChangesAsync(ct); }

    [AgentAction("s3.cat_edit")]
    public async Task CatEdit(int id, CancellationToken ct) { var c = await db.Pets.OfType<S3Cat>().SingleAsync(x => x.Id == id, ct); c.Lives = 8; c.Name = "Tommy"; await db.SaveChangesAsync(ct); }

    [AgentAction("s3.pet_delete")]
    public async Task PetDelete(int id, CancellationToken ct) { db.Pets.Remove(await db.Pets.SingleAsync(x => x.Id == id, ct)); await db.SaveChangesAsync(ct); }
}
