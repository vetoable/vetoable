using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Xunit.Abstractions;

namespace Vetoable.Matrix.Tests;


public sealed class Final5TestActions(ShopDb db)
{
    /// <summary>R6: a row created in this run is deleted after an existing row was pointed at it; the database cascades.</summary>
    [AgentAction("k5.cascade_from_new_row")]
    public async Task CascadeFromNewRow(int refundId, bool sameInstance, CancellationToken ct)
    {
        var n = new Order { Id = 2001, Customer = "New", Region = "ON" };
        db.Add(n);
        await db.SaveChangesAsync(ct);
        var r = await db.Refunds.SingleAsync(x => x.Id == refundId, ct);
        r.OrderId = 2001;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        n.Refunds.Clear(); // fix-up added r to n.Refunds; without it Remove(n) would track r and EF would cascade it in memory
        if (sameInstance) db.Remove(n); else db.Remove(new Order { Id = 2001 });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>R6c: a refund created in this run for a new order; the order is deleted after Clear.</summary>
    [AgentAction("k5.cascade_new_child")]
    public async Task CascadeNewChild(CancellationToken ct)
    {
        db.Add(new Order { Id = 2002, Customer = "New", Region = "ON" });
        await db.SaveChangesAsync(ct);
        db.Add(new Refund { OrderId = 2002, Amount = 1m, Reason = "ghost" });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        db.Remove(new Order { Id = 2002 });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>R7: two stubs for one row in two saves, each changing another column (a per-edit batch).</summary>
    [AgentAction("k5.two_stubs_one_row")]
    public async Task TwoStubsOneRow(int orderId, string status, string region, CancellationToken ct)
    {
        var a = new Order { Id = orderId };
        db.Attach(a);
        a.Status = status;
        db.Entry(a).Property(x => x.Status).IsModified = true;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var b = new Order { Id = orderId }; // Region "ON" from the initializer is b's original value in EF
        db.Attach(b);
        b.Region = region;
        db.Entry(b).Property(x => x.Region).IsModified = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>R7b: the same row, tracked; the action sets an original value by hand before the second save.</summary>
    [AgentAction("k5.tracked_fake_original")]
    public async Task TrackedFakeOriginal(int orderId, string region, CancellationToken ct)
    {
        var o = await db.Orders.SingleAsync(x => x.Id == orderId, ct);
        o.Status = "First";
        await db.SaveChangesAsync(ct);
        db.Entry(o).Property(x => x.Region).OriginalValue = "XX";
        o.Region = region;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>R8: a row seen before; then a new object with its key is added and the old object removed, in one save.</summary>
    [AgentAction("k5.add_and_remove_same_key")]
    public async Task AddAndRemoveSameKey(int orderId, string region, bool touchFirst, bool addFirst, CancellationToken ct)
    {
        var o = await db.Orders.SingleAsync(x => x.Id == orderId, ct);
        if (touchFirst) { o.Status = "Touched"; await db.SaveChangesAsync(ct); }
        db.ChangeTracker.Clear();
        var n = new Order { Id = orderId, Customer = o.Customer, Paid = o.Paid, Region = region, Status = "Readded" };
        if (addFirst) { db.Add(n); db.Remove(o); }
        else { db.Remove(o); db.Add(n); }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>T2d: two saves; a transaction interceptor acts at the second savepoint.</summary>
    [AgentAction("k5.two_saves")]
    public async Task TwoSaves(CancellationToken ct)
    {
        var a = await db.Orders.SingleAsync(x => x.Id == 1048, ct);
        a.Status = "First";
        await db.SaveChangesAsync(ct);
        var b = await db.Orders.SingleAsync(x => x.Id == 1050, ct);
        b.Status = "Second";
        await db.SaveChangesAsync(ct);
    }

    /// <summary>K6d: a context-less command that the regex reads as one nextval literal; PostgreSQL with backslash escapes reads two statements.</summary>
    public const string K6dSql = "SELECT nextval('X\\''::text::regclass) WHERE false; CREATE TABLE \"K6dProof\" (x int); --')";

    [AgentAction("k5.k6d")]
    public async Task K6d(CancellationToken ct)
    {
        var o = await db.Orders.SingleAsync(x => x.Id == 1048, ct);
        o.Status = "K6d";
        await db.SaveChangesAsync(ct);
        var cmd = db.GetService<IRawSqlCommandBuilder>().Build(K6dSql);
        await cmd.ExecuteNonQueryAsync(new RelationalCommandParameterObject(
            db.GetService<IRelationalConnection>(), null, null, null, db.GetService<IRelationalCommandDiagnosticsLogger>()), ct);
    }
}

/// <summary>T2d: at the N-th savepoint of a run, sends one whole transaction-control statement on the run's connection.</summary>
public sealed class ControlAtSavepoint5(string sql, int at) : DbTransactionInterceptor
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
                c.CommandText = sql;
                await c.ExecuteNonQueryAsync(ct);
            }
            catch (Exception ex) { Error = ex.GetType().Name + ": " + ex.Message; throw; }
        }
        return result;
    }
}

// ---- shapes ----
public sealed class H5Post { public int Id { get; set; } public string Title { get; set; } = ""; public List<H5Tag> Tags { get; set; } = new(); }
public sealed class H5Tag { public int Id { get; set; } public string Name { get; set; } = ""; public List<H5Post> Posts { get; set; } = new(); }
public abstract class H5Animal { public int Id { get; set; } public string Name { get; set; } = ""; }
public sealed class H5Dog : H5Animal { public string Breed { get; set; } = ""; }
public sealed class H5Invoice { public int Id { get; set; } public string Customer { get; set; } = ""; public List<H5Line> Lines { get; set; } = new(); }
public sealed class H5Line { public int InvoiceId { get; set; } public int LineNo { get; set; } public string Sku { get; set; } = ""; }
public class H5Vehicle { public int Id { get; set; } public string Name { get; set; } = ""; }
public sealed class H5Truck : H5Vehicle { public string Region { get; set; } = "ON"; }
public sealed class H5Code { public string Code { get; set; } = ""; public string Region { get; set; } = "ON"; }

public sealed class H5ShapesDb(DbContextOptions<H5ShapesDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<H5Post>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<H5Tag>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<H5Post>().HasMany(x => x.Tags).WithMany(t => t.Posts);
        b.Entity<H5Animal>().UseTptMappingStrategy().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<H5Dog>().ToTable("H5Dogs");
        b.Entity<H5Line>().HasKey(x => new { x.InvoiceId, x.LineNo });
        b.Entity<H5Invoice>().HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.InvoiceId);
        b.Entity<H5Vehicle>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<H5Truck>();
        b.Entity<H5Code>().HasKey(x => x.Code);
        b.AddVetoable();
    }
}

public sealed class H5ShapeActions(H5ShapesDb db)
{
    [AgentAction("k5.m2m_remove_readd")]
    public async Task M2MRemoveReadd(CancellationToken ct)
    {
        var post = await db.Set<H5Post>().Include(x => x.Tags).SingleAsync(x => x.Id == 1, ct);
        var tag = post.Tags.Single(t => t.Id == 1);
        post.Tags.Remove(tag);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var p2 = await db.Set<H5Post>().Include(x => x.Tags).SingleAsync(x => x.Id == 1, ct);
        p2.Tags.Add(await db.Set<H5Tag>().SingleAsync(t => t.Id == 1, ct));
        p2.Tags.Add(await db.Set<H5Tag>().SingleAsync(t => t.Id == 2, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("k5.tpt_stub_reuse")]
    public async Task TptStubReuse(CancellationToken ct)
    {
        var stub = new H5Dog();
        foreach (var id in new[] { 1, 2 })
        {
            stub.Id = id;
            db.Attach(stub);
            stub.Breed = "B" + id;
            stub.Name = "N" + id;
            db.Entry(stub).Property(x => x.Breed).IsModified = true;
            db.Entry(stub).Property(x => x.Name).IsModified = true;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    [AgentAction("k5.composite_key_to_new_row")]
    public async Task CompositeKeyToNewRow(CancellationToken ct)
    {
        var inv = new H5Invoice { Customer = "C" };
        inv.Lines.Add(new H5Line { LineNo = 1, Sku = "A" });
        db.Add(inv);
        await db.SaveChangesAsync(ct);
        var id = inv.Id;
        db.ChangeTracker.Clear();
        var line = new H5Line { InvoiceId = id, LineNo = 1 };
        db.Attach(line);
        line.Sku = "B";
        db.Entry(line).Property(x => x.Sku).IsModified = true;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        db.Remove(new H5Line { InvoiceId = id, LineNo = 1 });
        await db.SaveChangesAsync(ct);
        db.Add(new H5Line { InvoiceId = id, LineNo = 1, Sku = "C" });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("k5.base_stub_for_derived_row")]
    public async Task BaseStubForDerivedRow(int id, string name, CancellationToken ct)
    {
        var stub = new H5Vehicle { Id = id };
        db.Attach(stub);
        stub.Name = name;
        db.Entry(stub).Property(x => x.Name).IsModified = true;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("k5.case_keys")]
    public async Task CaseKeys(string first, string second, string r1, string r2, CancellationToken ct)
    {
        foreach (var (code, region) in new[] { (first, r1), (second, r2) })
        {
            var s = new H5Code { Code = code };
            db.Attach(s);
            s.Region = region;
            db.Entry(s).Property(x => x.Region).IsModified = true;
        }
        await db.SaveChangesAsync(ct);
    }
}

[Collection("db")]
public class Final5Tests(Databases dbs, ITestOutputHelper output)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private Shop Shop(Provider p, bool scoped = false, IInterceptor? interceptor = null, Action<DbContextOptionsBuilder>? use = null)
    {
        var shop = new Shop(true, useDatabase: use ?? dbs.Fresh(p), interceptor: interceptor,
            extra: s => s.AddScoped<Final5TestActions>(),
            configureVetoable: v =>
            {
                v.AddActions<Final5TestActions>();
                if (scoped) v.AddRowScope<Order>(who => who.Id == "jordan" ? o => o.Region == "ON" : o => true);
            });
        shop.Query(db =>
        {
            db.Orders.Add(new Order { Id = 1050, Customer = "Cleo", Paid = 5m, Region = "ON" });
            db.Refunds.Add(new Refund { OrderId = 1048, Amount = 2m, Reason = "seed" });
            return db.SaveChanges();
        });
        return shop;
    }

    private static string Show(ChangeSet cs, Diff? d = null) =>
        string.Join(" | ", (d ?? cs.Diff).Changes.Select(c => $"{c.Entity} {c.Key} {c.Kind}: " + string.Join(", ", c.Fields.Select(f => $"{f.Field} {f.Before}->{f.After}"))));

    private async Task<(ChangeSet? Proposed, ChangeSet? Done, string Text)> Run(Shop shop, Principal author, string action, object args)
    {
        ChangeSet cs;
        try { cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call(action, args), author, InitiatorKind.Human); }
        catch (Exception ex) { var t = "REFUSED " + ex.GetType().Name + ": " + ex.Message; output.WriteLine(t); return (null, null, t); }
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        var text = $"{Show(cs)} => {done.Status} {done.StatusReason}";
        output.WriteLine(text);
        return (cs, done, text);
    }

    // ---------- R6: cascade from a row created in this run ----------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R6a_deleting_a_new_row_that_an_existing_row_was_moved_under_is_refused(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, done, _) = await Run(shop, Priya, "k5.cascade_from_new_row", new { refundId = 1, sameInstance = false });
        var exists = shop.Query(db => db.Refunds.Any(r => r.Id == 1));
        output.WriteLine($"{p}: refund 1 exists after: {exists}");
        Assert.Null(cs); // refused: deleting the new order would cascade to refund 1, which the change does not show
        Assert.True(exists);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R6b_the_same_with_the_same_instance(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, done, _) = await Run(shop, Priya, "k5.cascade_from_new_row", new { refundId = 1, sameInstance = true });
        var exists = shop.Query(db => db.Refunds.Any(r => r.Id == 1));
        output.WriteLine($"{p}: refund 1 exists after: {exists}");
        Assert.Null(cs);
        Assert.True(exists);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R6c_a_new_child_of_a_deleted_new_row_is_never_shown_as_added(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, done, _) = await Run(shop, Priya, "k5.cascade_new_child", new { });
        var ghosts = shop.Query(db => db.Refunds.Count(r => r.Reason == "ghost"));
        output.WriteLine($"{p}: ghost refunds after: {ghosts}");
        Assert.Null(cs); // refused: the delete would cascade to a row the change shows as added
        Assert.Equal(0, ghosts);
    }

    // ---------- R7: before-image of a column first seen in a later save ----------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R7_before_of_a_column_first_seen_in_a_later_save_comes_from_the_database(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, done, _) = await Run(shop, Priya, "k5.two_stubs_one_row", new { orderId = 1049, status = "Held", region = "NB" });
        var region = cs!.Diff.Changes.Single().Fields.Single(f => f.Field == "Region");
        Assert.Equal(("QC", "NB"), (region.Before, region.After)); // the database had QC, never the stub's initializer
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R7b_a_hand_set_original_value_is_never_the_before_value(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, done, _) = await Run(shop, Priya, "k5.tracked_fake_original", new { orderId = 1048, region = "NB" });
        var region = cs!.Diff.Changes.Single().Fields.Single(f => f.Field == "Region");
        Assert.Equal(("ON", "NB"), (region.Before, region.After));
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_R7_jordan_cannot_use_it_to_reach_a_row_outside_her_scope(Provider p)
    {
        await using var shop = Shop(p, scoped: true);
        var (cs, _, _) = await Run(shop, Jordan, "k5.two_stubs_one_row", new { orderId = 1049, status = "Held", region = "ON" });
        Assert.Null(cs);
        Assert.Equal("QC", shop.Query(db => db.Orders.Single(o => o.Id == 1049).Region));
    }

    // ---------- R8: Added + Deleted with one key in one save, the row seen before ----------

    [Theory]
    [InlineData(Provider.Sqlite, true, true)]
    [InlineData(Provider.Sqlite, true, false)]
    [InlineData(Provider.Sqlite, false, true)]
    [InlineData(Provider.Postgres, true, true)]
    [InlineData(Provider.SqlServer, true, true)]
    public async Task R8_add_and_remove_one_key_in_one_save_never_moves_a_row_out_of_scope(Provider p, bool touchFirst, bool addFirst)
    {
        await using var shop = Shop(p, scoped: true);
        var (cs, done, text) = await Run(shop, Jordan, "k5.add_and_remove_same_key", new { orderId = 1048, region = "QC", touchFirst, addFirst });
        var row = shop.Query(db => db.Orders.AsNoTracking().SingleOrDefault(o => o.Id == 1048));
        output.WriteLine($"{p} touch={touchFirst} addFirst={addFirst}: 1048 now {row?.Region}/{row?.Status}");
        Assert.NotEqual("QC", row?.Region); // Jordan must not move 1048 out of her scope
    }

    // ---------- T2d: one whole transaction-control statement at a savepoint (SQL Server) ----------

    [Theory]
    [InlineData("COMMIT")]
    [InlineData("COMMIT TRANSACTION")]
    [InlineData("ROLLBACK")]
    [InlineData("BEGIN TRAN")]
    public async Task T2d_SqlServer_no_whole_transaction_control_statement_from_an_interceptor(string sql)
    {
        var ic = new ControlAtSavepoint5(sql, 2);
        await using var shop = Shop(Provider.SqlServer, interceptor: ic);
        ChangeSet? cs = null;
        string outcome;
        try { cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("k5.two_saves", new { }), Priya, InitiatorKind.Human); outcome = "proposed " + cs.Status; }
        catch (Exception ex) { outcome = "REFUSED " + ex.GetType().Name + ": " + ex.Message; }
        var s1048 = shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status);
        var s1050 = shop.Query(db => db.Orders.Single(o => o.Id == 1050).Status);
        output.WriteLine($"{sql}: savepoints {ic.Savepoints}, interceptor error {ic.Error ?? "none"}; {outcome}; after dry-run 1048={s1048}, 1050={s1050}");
        // The dry-run must leave the database as it was.
        Assert.Equal("Delivered", s1048);
        Assert.Equal("Delivered", s1050);
    }

    // ---------- K6d: backslash escapes on PostgreSQL ----------

    [Fact]
    public void K6d_a_backslash_in_the_literal_is_not_a_sequence_read() =>
        Assert.False((bool)typeof(VetoableBuilder).Assembly.GetType("Vetoable.EntityFrameworkCore.RunGuard")!
            .GetMethod("IsSequenceRead", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [Final5TestActions.K6dSql])!);

    [Fact]
    public async Task K6d_Postgres_with_standard_conforming_strings_off_runs_no_DDL()
    {
        var fresh = dbs.Fresh(Provider.Postgres);
        var b = new DbContextOptionsBuilder();
        fresh(b);
        var cs = b.Options.Extensions.OfType<RelationalOptionsExtension>().Single().ConnectionString + ";Options=-c standard_conforming_strings=off";
        await using var shop = Shop(Provider.Postgres, use: o => o.UseNpgsql(cs));
        var (_, done, text) = await Run(shop, Priya, "k5.k6d", new { });
        var proof = shop.Query(db => db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_class WHERE relname = 'K6dProof'").AsEnumerable().Single());
        output.WriteLine($"K6dProof tables: {proof}");
        Assert.Equal(0, proof); // green = holds
    }

    // ---------- shapes ----------

    private ServiceProvider Make(Provider p, Action<VetoableBuilder>? more = null, Action<H5ShapesDb>? seed = null)
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddDbContext<H5ShapesDb>(o => use(o));
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddScoped<H5ShapeActions>();
        s.AddVetoable<H5ShapesDb>(v => { v.AddActions<H5ShapeActions>(); more?.Invoke(v); });
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<H5ShapesDb>();
        db.Database.EnsureCreated();
        seed?.Invoke(db);
        db.SaveChanges();
        return sp;
    }

    private async Task<(ChangeSet? Cs, ChangeSet? Done)> RunShape(ServiceProvider sp, Principal author, string action, object args)
    {
        var v = sp.GetRequiredService<ChangeSetService>();
        ChangeSet cs;
        try { cs = await v.ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call(action, args), author, InitiatorKind.Human); }
        catch (Exception ex) { output.WriteLine("REFUSED " + ex.GetType().Name + ": " + ex.Message); return (null, null); }
        var done = await v.ApproveAsync(cs.Id, Marcus);
        output.WriteLine($"{Show(cs)} => {done.Status} {done.StatusReason}");
        if (done.AppliedDiff is { } ad) output.WriteLine("applied: " + Show(cs, ad));
        return (cs, done);
    }

    private static T Q<T>(ServiceProvider sp, Func<H5ShapesDb, T> f) { using var s = sp.CreateScope(); return f(s.ServiceProvider.GetRequiredService<H5ShapesDb>()); }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_M2M_remove_and_re_add_a_join_row_shows_only_the_net_change(Provider p)
    {
        await using var sp = Make(p, seed: db =>
        {
            var t1 = new H5Tag { Id = 1, Name = "a" }; var t2 = new H5Tag { Id = 2, Name = "b" };
            db.AddRange(t1, t2, new H5Post { Id = 1, Title = "p", Tags = [t1] });
        });
        var (cs, done) = await RunShape(sp, Priya, "k5.m2m_remove_readd", new { });
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
        var change = Assert.Single(cs!.Diff.Changes);
        Assert.Equal(ChangeKind.Added, change.Kind);
        Assert.Equal(2, Q(sp, db => db.Set<H5Post>().Include(x => x.Tags).Single().Tags.Count));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_TPT_one_stub_for_two_derived_rows_shows_both(Provider p)
    {
        await using var sp = Make(p, seed: db => db.AddRange(new H5Dog { Id = 1, Name = "a", Breed = "x" }, new H5Dog { Id = 2, Name = "b", Breed = "y" }));
        var (cs, done) = await RunShape(sp, Priya, "k5.tpt_stub_reuse", new { });
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
        Assert.Equal(["1", "2"], cs!.Diff.Changes.Select(c => c.Key).Order().ToArray());
        Assert.All(cs.Diff.Changes, c => Assert.Equal(2, c.Fields.Count));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_composite_key_with_a_part_to_a_new_row_stays_one_row(Provider p)
    {
        await using var sp = Make(p);
        var (cs, done) = await RunShape(sp, Priya, "k5.composite_key_to_new_row", new { });
        Assert.Equal(ChangeSetStatus.Applied, done!.Status);
        var line = Assert.Single(cs!.Diff.Changes, c => c.Entity == "H5Line");
        Assert.Equal(ChangeKind.Added, line.Kind);
        Assert.Equal("+1,1", line.Key);
        Assert.Equal("C", line.Fields.Single(f => f.Field == "Sku").After);
        var realId = Q(sp, db => db.Set<H5Invoice>().Single().Id);
        Assert.Equal($"{realId},1", done.AppliedDiff!.Changes.Single(c => c.Entity == "H5Line").Key);
        Assert.Equal("C", Q(sp, db => db.Set<H5Line>().Single().Sku));
    }

    [Fact]
    public void TPH_a_row_scope_on_a_derived_type_is_refused_at_startup()
    {
        using var sp = Make(Provider.Sqlite, more: v => { v.AllRows<H5Vehicle>(); v.AddRowScope<H5Truck>(who => t => t.Region == "ON"); });
        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<SemanticModel>());
        Assert.Contains("root of an inheritance hierarchy", ex.Message);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task TPH_a_scope_on_the_root_that_tests_the_type_stops_a_base_type_stub(Provider p)
    {
        await using var sp = Make(p,
            more: v => v.AddRowScope<H5Vehicle>(who => who.Id == "jordan" ? x => !(x is H5Truck) || ((H5Truck)x).Region == "ON" : x => true),
            seed: db => db.AddRange(new H5Truck { Id = 5, Name = "qc-truck", Region = "QC" }));
        var (cs, _) = await RunShape(sp, Jordan, "k5.base_stub_for_derived_row", new { id = 5, name = "renamed" });
        Assert.Null(cs);
        Assert.Equal("qc-truck", Q(sp, db => db.Set<H5Vehicle>().Single(x => x.Id == 5).Name));
    }

    [Fact]
    public async Task C12_SqlServer_two_objects_one_row_by_case_never_apply_two_values()
    {
        await using var sp = Make(Provider.SqlServer, seed: db => db.Add(new H5Code { Code = "abc", Region = "ON" }));
        var (cs, done) = await RunShape(sp, Priya, "k5.case_keys", new { first = "abc", second = "ABC", r1 = "NB", r2 = "QC" });
        var region = Q(sp, db => db.Set<H5Code>().Single().Region);
        output.WriteLine($"region now {region}; rows {Q(sp, db => db.Set<H5Code>().Count())}");
        var (cs2, done2) = await RunShape(sp, Priya, "k5.case_keys", new { first = "abc", second = "ABC ", r1 = "NB", r2 = "NB" });
        output.WriteLine($"region now {Q(sp, db => db.Set<H5Code>().Single().Region)}");
        Assert.True(done is null || done.Status != ChangeSetStatus.Applied); // different values on one row must not apply
    }
}
