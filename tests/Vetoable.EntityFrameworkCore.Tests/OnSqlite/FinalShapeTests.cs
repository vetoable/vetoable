// The SQLite cases of tests/Vetoable.Matrix.Tests/FinalShapeTests.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

public sealed class SBlog { public int Id { get; set; } public string Title { get; set; } = ""; public SAddress Addr { get; set; } = new(); }
public sealed class SAddress { public string Street { get; set; } = ""; }
public sealed class SPost { public int Id { get; set; } public string Title { get; set; } = ""; public List<STag> Tags { get; set; } = new(); }
public sealed class STag { public int Id { get; set; } public string Name { get; set; } = ""; public List<SPost> Posts { get; set; } = new(); }
public sealed class SBasket { public int Id { get; set; } public string Owner { get; set; } = ""; public List<SLine> Lines { get; set; } = new(); }
public sealed class SLine { public int BasketId { get; set; } public int LineNo { get; set; } public string Sku { get; set; } = ""; }
public sealed class SGadget
{
    public int Id { get; set; }
    public bool Active { get; set; }
    public int Qty { get; set; }
    public SLoc Loc { get; set; } = new();
}
public sealed class SLoc { public string City { get; set; } = ""; public SGeo Geo { get; set; } = new(); }
public sealed class SGeo { public double Lat { get; set; } }
public sealed class SBox { public int Id { get; set; } public string Label { get; set; } = ""; public List<SItem> Items { get; set; } = new(); }
public sealed class SItem { public string Sku { get; set; } = ""; public int Qty { get; set; } }
public sealed class SKennel { public int Id { get; set; } public List<SPet> Pets { get; set; } = new(); }
public sealed class SPet { public int Id { get; set; } public string Name { get; set; } = ""; }


/// <summary>The v0.1 shapes that must work: owned in the owner's table, m2m, a key with an FK to a new row, store defaults, single-level complex.</summary>
public sealed class ShapeDb(DbContextOptions<ShapeDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<SBlog>().OwnsOne(x => x.Addr);
        b.Entity<SPost>().HasMany(p => p.Tags).WithMany(t => t.Posts);
        b.Entity<SBasket>().HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.BasketId);
        b.Entity<SLine>().HasKey(l => new { l.BasketId, l.LineNo });
        b.Entity<SLine>().Property(l => l.LineNo).ValueGeneratedNever();
        b.Entity<SGadget>().Property(g => g.Id).ValueGeneratedNever();
        b.Entity<SGadget>().Property(g => g.Active).HasDefaultValue(true);
        b.Entity<SGadget>().Property(g => g.Qty).HasDefaultValue(5);
        b.Entity<SGadget>().ComplexProperty(g => g.Loc, l => l.Ignore(x => x.Geo));
        b.Entity<SBox>().Ignore(x => x.Items);
        b.Entity<SKennel>().Ignore(x => x.Pets);
        b.AddVetoable();
    }
}

/// <summary>Shapes v0.1 refuses at startup (matrix B6, B8, B21): each in its own model.</summary>
public sealed class RefusedShapeDb(string shape) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder o) =>
        o.UseSqlite("DataSource=:memory:").ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, ShapeModelCacheKey>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        switch (shape)
        {
            case "nested": b.Entity<SGadget>().ComplexProperty(g => g.Loc, l => l.ComplexProperty(x => x.Geo)); break;
            case "json": b.Entity<SBox>().ComplexCollection(x => x.Items, i => i.ToJson()); break;
            case "ownsmany": b.Entity<SKennel>().OwnsMany(k => k.Pets); break;
            case "owntable": b.Entity<SBlog>().OwnsOne(x => x.Addr, a => a.ToTable("Addresses")); break;
        }
        b.AddVetoable();
    }
    public override int GetHashCode() => shape.GetHashCode();
}

public sealed class ShapeModelCacheKey : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) => (context.GetType(), (context as RefusedShapeDb)?.GetHashCode(), designTime);
}

public sealed class ShapeActions(ShapeDb db)
{
    [AgentAction("shp.blog_delete")] public async Task BlogDelete(int id, CancellationToken ct) { db.Remove(await db.Set<SBlog>().SingleAsync(x => x.Id == id, ct)); await db.SaveChangesAsync(ct); }
    [AgentAction("shp.lat_unused")] public async Task Lat(int id, double lat, CancellationToken ct) { (await db.Set<SGadget>().SingleAsync(x => x.Id == id, ct)).Loc.Geo.Lat = lat; await db.SaveChangesAsync(ct); }
    [AgentAction("shp.gadget_new")] public async Task GadgetNew(int id, CancellationToken ct) { db.Add(new SGadget { Id = id, Active = false, Qty = 0, Loc = new SLoc { City = "Kyiv" } }); await db.SaveChangesAsync(ct); }
    [AgentAction("shp.basket_new")] public async Task BasketNew(bool twoSaves, CancellationToken ct)
    {
        var basket = new SBasket { Owner = "jordan" };
        db.Add(basket);
        if (twoSaves) await db.SaveChangesAsync(ct);
        basket.Lines.Add(new SLine { LineNo = 1, Sku = "a" });
        basket.Lines.Add(new SLine { LineNo = 2, Sku = "b" });
        await db.SaveChangesAsync(ct);
    }
    [AgentAction("shp.post_new")] public async Task PostNew(int tagId, CancellationToken ct)
    {
        db.Add(new SPost { Title = "p", Tags = [await db.Set<STag>().SingleAsync(t => t.Id == tagId, ct)] });
        await db.SaveChangesAsync(ct);
    }
    [AgentAction("shp.blog_twice")] public async Task BlogTwice(int id, CancellationToken ct)
    {
        (await db.Set<SBlog>().SingleAsync(x => x.Id == id, ct)).Title = "b";
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var again = await db.Set<SBlog>().SingleAsync(x => x.Id == id, ct);
        again.Title = "c";
        await db.SaveChangesAsync(ct);
    }
}


/// <summary>Final review S1-S5 as regression tests on three providers.</summary>
[Collection("sqlite-db")]
public class FinalShapeTests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private sealed class Host : IAsyncDisposable
    {
        public required ServiceProvider Services;
        public ChangeSetService Vetoable => Services.GetRequiredService<ChangeSetService>();
        public ActionRegistry Actions => Services.GetRequiredService<ActionRegistry>();
        public T Query<T>(Func<ShapeDb, T> f) { using var s = Services.CreateScope(); return f(s.ServiceProvider.GetRequiredService<ShapeDb>()); }
        public async ValueTask DisposeAsync() { Query(db => db.Database.ForCleanup().EnsureDeleted()); await Services.DisposeAsync(); }
    }

    private Host Make(Provider p)
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddDbContext<ShapeDb>(o => use(o));
        s.AddScoped<ShapeActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<ShapeDb>(v => v.AddActions<ShapeActions>());
        var h = new Host { Services = s.BuildServiceProvider() };
        h.Query(db =>
        {
            db.Database.EnsureCreated();
            db.Add(new SBlog { Title = "a", Addr = new SAddress { Street = "Main" } });
            db.Add(new STag { Name = "t" });
            db.Add(new SGadget { Id = 1, Active = true, Qty = 1, Loc = new SLoc { City = "Lviv" } });
            return db.SaveChanges();
        });
        return h;
    }

    private static async Task<ChangeSet> ProposeAndApprove(Host h, string action, object args)
    {
        var cs = await h.Vetoable.ProposeAsync(h.Actions.Call(action, args), Jordan, InitiatorKind.Human);
        var done = await h.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{action}: {done.Status} {done.StatusReason}");
        return cs;
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Deleting_the_owner_of_an_owned_type_works_S4(Provider p)
    {
        await using var h = Make(p);
        await ProposeAndApprove(h, "shp.blog_delete", new { id = 1 });
        Assert.Equal(0, h.Query(db => db.Set<SBlog>().Count()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Store_default_on_the_sentinel_is_shown_as_set_by_the_database_S2(Provider p)
    {
        await using var h = Make(p);
        var cs = await ProposeAndApprove(h, "shp.gadget_new", new { id = 2 });
        var fields = cs.Diff.Changes.Single(c => c.Entity == "SGadget").Fields;
        Assert.True(fields.Any(f => f is { Field: "Qty", After: "(set by the database)" }), string.Join(";", fields.Select(f => $"{f.Field}={f.After}")));
        // EF sends false for the bool (it warns about the sentinel), so false is what the approver sees and what is stored;
        // the after-image check would refuse the run if the database had stored anything else.
        Assert.Contains(fields, f => f is { Field: "Active", After: "false" });
        Assert.Equal((false, 5), h.Query(db => db.Set<SGadget>().Where(g => g.Id == 2).Select(g => new { g.Active, g.Qty }).AsEnumerable().Select(g => (g.Active, g.Qty)).Single()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Order_with_lines_whose_key_holds_the_new_order_applies_S3(Provider p)
    {
        await using var h = Make(p);
        var one = await ProposeAndApprove(h, "shp.basket_new", new { twoSaves = false });
        Assert.All(one.Diff.Changes.Where(c => c.Entity == "SLine"), l => Assert.StartsWith("+1,", l.Key));
        await ProposeAndApprove(h, "shp.basket_new", new { twoSaves = true });
        Assert.Equal(4, h.Query(db => db.Set<SLine>().Count()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task New_post_with_an_existing_tag_applies_B11(Provider p)
    {
        await using var h = Make(p);
        await ProposeAndApprove(h, "shp.post_new", new { tagId = 1 });
        Assert.Single(h.Query(db => db.Set<SPost>().Include(x => x.Tags).Single().Tags));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_same_row_through_two_instances_is_one_change_S5(Provider p)
    {
        await using var h = Make(p);
        var cs = await ProposeAndApprove(h, "shp.blog_twice", new { id = 1 });
        Assert.True(cs.Diff.Changes.Count(c => c.Entity == "SBlog") == 1, string.Join(" | ", cs.Diff.Changes.Select(c => $"{c.Entity}[{c.Key}] " + string.Join(",", c.Fields.Select(f => $"{f.Field}:{f.Before}->{f.After}")))));
        var blog = cs.Diff.Changes.Single(c => c.Entity == "SBlog");
        Assert.Contains(blog.Fields, f => f is { Field: "Title", Before: "a", After: "c" });
    }

    [Theory]
    [InlineData("nested", "nested complex type")]
    [InlineData("json", "complex collection")]
    [InlineData("ownsmany", "OwnsMany")]
    public void Shapes_v01_cannot_show_do_not_stop_startup_but_are_named_S1(string shape, string reason)
    {
        using var ctx = new RefusedShapeDb(shape);
        ModelValidation.ThrowIfUnsupported(ctx.Model); // ADR 0027 §5: the app starts; a write to the shape is refused in the run
        Assert.Contains(ModelValidation.Unshowable(ctx.Model), line => line.Contains(reason));
    }

    [Fact]
    public void An_owned_type_in_its_own_table_is_shown_as_fields_of_its_owner_S1()
    {
        using var ctx = new RefusedShapeDb("owntable");
        ModelValidation.ThrowIfUnsupported(ctx.Model);
        Assert.Empty(ModelValidation.Unshowable(ctx.Model));
    }
}
