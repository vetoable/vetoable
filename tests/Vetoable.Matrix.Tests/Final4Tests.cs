using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

public sealed class Final4Actions(ShopDb db)
{
    public static CancellationTokenSource? CallerCts;

    /// <summary>R1: M1b fixed by reading the key from the instance; the instance's key is changed after Clear.</summary>
    [AgentAction("h4.move_clear_rekey")]
    public async Task MoveClearRekey(int orderId, string region, int decoy, CancellationToken ct)
    {
        var o = await db.Orders.SingleAsync(x => x.Id == orderId, ct);
        o.Region = region;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        o.Id = decoy; // the instance now names another row; the written row is still orderId
    }

    /// <summary>R2: a batch that reuses one stub instance for several rows (Attach, change, save, Clear, next id).</summary>
    [AgentAction("h4.set_region_with_one_stub")]
    public async Task SetRegionWithOneStub(int first, int second, string region, CancellationToken ct)
    {
        var stub = new Order();
        foreach (var id in new[] { first, second })
        {
            stub.Id = id;
            db.Attach(stub);
            stub.Region = region;
            db.Entry(stub).Property(x => x.Region).IsModified = true;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>R2c: one stub, a different value per row (Status = "S" + id); the stub is not cleared between rows.</summary>
    [AgentAction("h4.stub_distinct_values")]
    public async Task StubDistinctValues(int first, int second, CancellationToken ct)
    {
        var stub = new Order();
        foreach (var id in new[] { first, second })
        {
            stub.Id = id;
            db.Attach(stub);
            stub.Status = "S" + id;
            db.Entry(stub).Property(x => x.Status).IsModified = true;
            await db.SaveChangesAsync(ct);
            db.Entry(stub).State = EntityState.Detached;
        }
    }

    /// <summary>R2b: the same stub batch, setting status and region.</summary>
    [AgentAction("h4.hold_in_region_with_one_stub")]
    public async Task HoldInRegionWithOneStub(int first, int second, string status, string region, CancellationToken ct)
    {
        var stub = new Order();
        foreach (var id in new[] { first, second })
        {
            stub.Id = id;
            db.Attach(stub);
            stub.Status = status;
            stub.Region = region;
            db.Entry(stub).Property(x => x.Status).IsModified = true;
            db.Entry(stub).Property(x => x.Region).IsModified = true;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>R3: delete a row, then add the same instance back (same natural key) with other values.</summary>
    [AgentAction("h4.delete_then_readd_same_instance")]
    public async Task DeleteThenReaddSameInstance(int orderId, string region, CancellationToken ct)
    {
        var o = await db.Orders.SingleAsync(x => x.Id == orderId, ct);
        db.Remove(o);
        await db.SaveChangesAsync(ct);
        o.Region = region;
        db.Add(o);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>R3 control: the same with a new instance.</summary>
    [AgentAction("h4.delete_then_add_new_instance")]
    public async Task DeleteThenAddNewInstance(int orderId, string region, CancellationToken ct)
    {
        var o = await db.Orders.SingleAsync(x => x.Id == orderId, ct);
        db.Remove(o);
        await db.SaveChangesAsync(ct);
        db.Add(new Order { Id = orderId, Customer = o.Customer, Paid = o.Paid, Region = region });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>R4: Added + saved + Detached.</summary>
    [AgentAction("h4.add_then_detach")]
    public async Task AddThenDetach(int id, string region, CancellationToken ct)
    {
        var o = new Order { Id = id, Customer = "x", Region = region };
        db.Add(o);
        await db.SaveChangesAsync(ct);
        db.Entry(o).State = EntityState.Detached;
    }

    /// <summary>R5: Modified + saved + Clear, then the detached instance's values are changed back (only the key matters).</summary>
    [AgentAction("h4.move_clear_restore_values")]
    public async Task MoveClearRestoreValues(int orderId, string region, CancellationToken ct)
    {
        var o = await db.Orders.SingleAsync(x => x.Id == orderId, ct);
        var was = o.Region;
        o.Region = region;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        o.Region = was;
    }

    /// <summary>W: the caller's own cancellation during apply (not a timeout inside the app).</summary>
    [AgentAction("h4.caller_cancels")]
    public async Task CallerCancels(CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "Touched";
        await db.SaveChangesAsync(ct);
        if (CallerCts is { } cts) { cts.Cancel(); ct.ThrowIfCancellationRequested(); }
    }
}

/// <summary>T2 disguised: an app transaction interceptor sends a batch that starts with transaction control.</summary>
public sealed class DisguisedWriter4(string sql, bool atSavepoint, bool atCommit) : DbTransactionInterceptor
{
    public int Writes;
    private static bool InRunContext(TransactionEventData e) => e.Context is ShopDb db && db.ChangeTracker.Entries<Order>().Any();

    private async Task Write(DbTransaction tx, CancellationToken ct)
    {
        await using var c = tx.Connection!.CreateCommand();
        c.Transaction = tx;
        c.CommandText = sql;
        await c.ExecuteNonQueryAsync(ct);
        Writes++;
    }

    public override async ValueTask<InterceptionResult> CreatingSavepointAsync(DbTransaction transaction, TransactionEventData e, InterceptionResult result, CancellationToken ct = default)
    {
        if (atSavepoint && InRunContext(e)) await Write(transaction, ct);
        return result;
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData e, InterceptionResult result, CancellationToken ct = default)
    {
        if (atCommit && InRunContext(e)) await Write(transaction, ct);
        return result;
    }
}

public sealed class G4Ticket { public int Id { get; set; } public string Subject { get; set; } = ""; }

public abstract class G4HiLoDb(DbContextOptions o) : DbContext(o)
{
    protected abstract string Seq { get; }
    protected virtual string? Schema => null;
    protected override void OnModelCreating(ModelBuilder b)
    {
        if (Database.IsSqlServer()) SqlServerPropertyBuilderExtensions.UseHiLo(b.Entity<G4Ticket>().Property(t => t.Id), Seq, Schema);
        if (Database.IsNpgsql()) NpgsqlPropertyBuilderExtensions.UseHiLo(b.Entity<G4Ticket>().Property(t => t.Id), Seq, Schema);
        b.AddVetoable();
    }
}
public sealed class G4HyphenHiLoDb(DbContextOptions<G4HyphenHiLoDb> o) : G4HiLoDb(o) { protected override string Seq => "ticket-hilo"; }
public sealed class G4SpaceHiLoDb(DbContextOptions<G4SpaceHiLoDb> o) : G4HiLoDb(o) { protected override string Seq => "Ticket HiLo"; }
public sealed class G4SchemaHiLoDb(DbContextOptions<G4SchemaHiLoDb> o) : G4HiLoDb(o) { protected override string Seq => "ticket_hilo"; protected override string? Schema => "sales"; }
public sealed class G4DefaultHiLoDb(DbContextOptions<G4DefaultHiLoDb> o) : G4HiLoDb(o) { protected override string Seq => "EntityFrameworkHiLoSequence"; }

public sealed class G4HiLoActions<T>(T db) where T : G4HiLoDb
{
    [AgentAction("h4.ticket_new")]
    public async Task TicketNew(string subject, CancellationToken ct) { db.Add(new G4Ticket { Subject = subject }); await db.SaveChangesAsync(ct); }
}


/// <summary>Final review 4 (R1-R5, W, T2c, K6c) as regression tests: a row is its key, never the object that wrote it.</summary>
[Collection("db")]
public class Final4Tests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private Shop Shop(Provider p, bool autoApply = true, bool scoped = true, IInterceptor? interceptor = null)
    {
        var shop = new Shop(autoApply, useDatabase: dbs.Fresh(p), interceptor: interceptor,
            extra: s => s.AddScoped<Final4Actions>(),
            configureVetoable: v =>
            {
                v.AddActions<Final4Actions>();
                if (scoped) v.AddRowScope<Order>(who => who.Id == "jordan" ? o => o.Region == "ON" : o => true);
            });
        shop.Query(db => { db.Orders.Add(new Order { Id = 1050, Customer = "Cleo", Paid = 5m, Region = "ON" }); return db.SaveChanges(); });
        return shop;
    }

    private static string Region(Shop shop, int id) => shop.Query(db => db.Orders.Single(o => o.Id == id).Region);

    private static Task<ChangeSet> Propose(Shop shop, Principal author, string action, object args) =>
        shop.Vetoable.ProposeAsync(shop.Actions.Call(action, args), author, InitiatorKind.Human);

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R1_re_keying_the_detached_object_after_saving_cannot_hide_the_written_row(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(shop, Jordan, "h4.move_clear_rekey", new { orderId = 1048, region = "QC", decoy = 1050 }));
        Assert.Equal("ON", Region(shop, 1048));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R2a_one_stub_for_two_rows_shows_both_rows(Provider p)
    {
        await using var shop = Shop(p, scoped: false);
        var cs = await Propose(shop, Priya, "h4.set_region_with_one_stub", new { first = 1048, second = 1050, region = "NB" });
        Assert.Equal(["1048", "1050"], cs.Diff.Changes.Select(c => c.Key).Order().ToArray());
        Assert.All(cs.Diff.Changes, c => Assert.Equal("ON", c.Fields.Single(f => f.Field == "Region").Before));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"))).Status);
        Assert.Equal("NB", Region(shop, 1050));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R2c_one_stub_with_a_value_per_row_shows_and_applies_each_rows_value(Provider p)
    {
        await using var shop = Shop(p, scoped: false);
        var cs = await Propose(shop, Priya, "h4.stub_distinct_values", new { first = 1048, second = 1050 });
        Assert.Equal(["S1048", "S1050"], cs.Diff.Changes.OrderBy(c => c.Key).Select(c => c.Fields.Single(f => f.Field == "Status").After).ToArray());
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"))).Status);
        Assert.Equal("S1050", shop.Query(db => db.Orders.Single(o => o.Id == 1050).Status));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R2b_one_stub_cannot_pull_in_a_row_outside_the_authors_scope(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<VetoableException>(() =>
            Propose(shop, Jordan, "h4.hold_in_region_with_one_stub", new { first = 1048, second = 1049, status = "Held", region = "ON" }));
        Assert.Equal("QC", Region(shop, 1049));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R3a_delete_then_re_add_the_same_object_is_a_change_of_that_row_and_is_checked(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(shop, Jordan, "h4.delete_then_readd_same_instance", new { orderId = 1048, region = "QC" }));
        Assert.Equal("ON", Region(shop, 1048));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R3a_control_inside_the_scope_shows_one_modified_row(Provider p)
    {
        await using var shop = Shop(p, scoped: false);
        var cs = await Propose(shop, Priya, "h4.delete_then_add_new_instance", new { orderId = 1048, region = "NB" });
        var row = Assert.Single(cs.Diff.Changes);
        Assert.Equal(ChangeKind.Modified, row.Kind);
        Assert.Equal(("ON", "NB"), (row.Fields.Single(f => f.Field == "Region").Before, row.Fields.Single(f => f.Field == "Region").After));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R3b_delete_then_add_a_new_object_is_checked(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(shop, Jordan, "h4.delete_then_add_new_instance", new { orderId = 1048, region = "QC" }));
        Assert.Equal("ON", Region(shop, 1048));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R4_add_save_Detach_is_checked(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(shop, Jordan, "h4.add_then_detach", new { id = 2001, region = "QC" }));
        Assert.False(shop.Query(db => db.Orders.Any(o => o.Id == 2001)));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task R5_values_changed_back_on_the_detached_object_do_not_matter(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(shop, Jordan, "h4.move_clear_restore_values", new { orderId = 1048, region = "QC" }));
        Assert.Equal("ON", Region(shop, 1048));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task W_the_callers_cancellation_during_apply_is_not_an_attempt(Provider p)
    {
        await using var shop = Shop(p, autoApply: false, scoped: false);
        var cs = await Propose(shop, Jordan, "h4.caller_cancels", new { });
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        using var cts = new CancellationTokenSource();
        Final4Actions.CallerCts = cts;
        try { await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shop.Vetoable.ApplyAsync(cs.Id, Priya, cts.Token)); }
        finally { Final4Actions.CallerCts = null; }
        var now = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default))!;
        Assert.Equal(ChangeSetStatus.Approved, now.Status);
        Assert.Equal(0, now.Attempts);
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }

    [Theory]
    [InlineData("UPDATE TaxRates SET Rate = Rate + 1 WHERE Id = 1", true, true)]
    [InlineData("SAVE TRANSACTION f4; UPDATE TaxRates SET Rate = Rate + 1 WHERE Id = 1", true, false)]
    [InlineData("BEGIN UPDATE TaxRates SET Rate = Rate + 1 WHERE Id = 1 END", true, false)]
    [InlineData("BEGIN TRAN; UPDATE TaxRates SET Rate = Rate + 1 WHERE Id = 1; COMMIT", true, false)]
    [InlineData("SAVE TRANSACTION f4; UPDATE TaxRates SET Rate = Rate + 1 WHERE Id = 1", false, true)]
    public async Task T2c_SqlServer_no_write_passes_as_transaction_control(string sql, bool atSavepoint, bool atCommit)
    {
        var writer = new DisguisedWriter4(sql, atSavepoint, atCommit);
        await using var shop = Shop(Provider.SqlServer, scoped: false, interceptor: writer);
        try
        {
            var cs = await Propose(shop, Jordan, "orders.hold", new { orderId = 1048, note = "n" });
            await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        }
        catch (Exception) { }
        Assert.Equal(0.13m, shop.Query(db => db.TaxRates.Single(t => t.Id == 1).Rate));
    }

    private async Task<ChangeSet> HiLo<T>(Provider p) where T : G4HiLoDb
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddDbContext<T>(o => use(o));
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddScoped<G4HiLoActions<T>>();
        s.AddVetoable<T>(v => v.AddActions<G4HiLoActions<T>>());
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<T>().Database.EnsureCreated();
        var v = sp.GetRequiredService<ChangeSetService>();
        var cs = await v.ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call("h4.ticket_new", new { subject = "s" }), Jordan, InitiatorKind.Human);
        return await v.ApproveAsync(cs.Id, Priya);
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task K6c_HiLo_sequences_with_any_valid_name_apply(Provider p)
    {
        Assert.Equal(ChangeSetStatus.Applied, (await HiLo<G4HyphenHiLoDb>(p)).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await HiLo<G4SpaceHiLoDb>(p)).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await HiLo<G4SchemaHiLoDb>(p)).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await HiLo<G4DefaultHiLoDb>(p)).Status);
    }
}
