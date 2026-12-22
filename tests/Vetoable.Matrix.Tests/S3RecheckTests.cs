using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.Agent;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

// Sprint 3 closing recheck (PR #49). A red Holds_ is a hole.

public sealed class S3rLoc { public string City { get; set; } = ""; }
public sealed class S3rGadget { public int Id { get; set; } public S3rLoc Loc { get; set; } = new(); }

public sealed class S3rDb(DbContextOptions<S3rDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<S3rGadget>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<S3rGadget>().ComplexProperty(x => x.Loc);
        b.AddVetoable();
    }
}

public sealed class S3rActions(S3rDb db)
{
    [AgentAction("s3r.move")]
    public async Task Move(int id, string city, CancellationToken ct)
    {
        (await db.Set<S3rGadget>().SingleAsync(x => x.Id == id, ct)).Loc.City = city;
        await db.SaveChangesAsync(ct);
    }
}

[Collection("db")]
public class S3RecheckTests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static Principal H(string id) => Principal.Human(id);

    private static async Task<ChangeSet> FinanceChange(Shop shop)
    {
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call(BuiltInActionNames.UpdateFields,
            new { entity = "Order", key = "1048", fields = new { Status = "Lost" } }), Jordan, InitiatorKind.Human);
        var done = await shop.Vetoable.ApproveAsync(cs.Id, H("fin1"));
        if (done.Status == ChangeSetStatus.Pending) done = await shop.Vetoable.ApproveAsync(cs.Id, H("fin2"));
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        return done;
    }

    private static async Task<(Shop Shop, ChangeSet R1)> RevertOfFinance()
    {
        var shop = new Shop(true, extra: s => s.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(new S3ByAction())));
        var o = await FinanceChange(shop);
        var r1 = await shop.Vetoable.ProposeRevertAsync(o.Id, H("fin2"));
        r1 = await shop.Vetoable.ApproveAsync(r1.Id, H("fin1"));
        Assert.Equal(ChangeSetStatus.Applied, r1.Status);
        return (shop, r1);
    }

    // ---- S3-1 one level deeper: a revert of a revert ----

    [Fact]
    public async Task Holds_a_revert_of_a_revert_is_approved_only_by_people_who_may_approve_the_first_original()
    {
        var (shop, r1) = await RevertOfFinance();
        await using var _ = shop;
        var r2 = await shop.Vetoable.ProposeRevertAsync(r1.Id, H("fin2")); // re-applies the finance change
        ChangeSet? done = null;
        try { done = await shop.Vetoable.ApproveAsync(r2.Id, H("mgr1")); } catch (VetoableForbiddenException) { }
        Assert.True(done is null, $"mgr1 (no right over the finance change) approved its re-application: {done?.Status}; Order 1048 = {shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status)}");
    }

    [Fact]
    public async Task Holds_people_who_may_approve_the_first_original_may_approve_a_revert_of_its_revert()
    {
        var (shop, r1) = await RevertOfFinance();
        await using var _ = shop;
        var r2 = await shop.Vetoable.ProposeRevertAsync(r1.Id, H("fin2"));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(r2.Id, H("fin1"))).Status);
    }

    // ---- S3-4: the "exists again" check and TPH siblings ----

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_a_deleted_row_whose_key_a_sibling_type_took_is_refused_with_a_reason(Provider p)
    {
        var s = new ServiceCollection();
        s.AddDbContext<S3Db>(dbs.Fresh(p));
        s.AddScoped<S3ShapeActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<S3Db>(v => v.AddActions<S3ShapeActions>());
        await using var sp = s.BuildServiceProvider();
        T Q<T>(Func<S3Db, T> f) { using var sc = sp.CreateScope(); return f(sc.ServiceProvider.GetRequiredService<S3Db>()); }
        Q(db => { db.Database.EnsureCreated(); db.Pets.Add(new S3Cat { Id = 7, Name = "Tom", Lives = 9 }); return db.SaveChanges(); });
        try
        {
            var v = sp.GetRequiredService<ChangeSetService>();
            var cs = await v.ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call("s3.pet_delete", new { id = 7 }), Jordan, InitiatorKind.Human);
            Assert.Equal(ChangeSetStatus.Applied, (await v.ApproveAsync(cs.Id, H("priya"))).Status);
            Q(db => { db.Pets.Add(new S3Dog { Id = 7, Name = "Rex", Breed = "corgi" }); return db.SaveChanges(); }); // same table, same key
            var ex = await Record.ExceptionAsync(() => v.ProposeRevertAsync(cs.Id, H("priya")));
            Assert.True(ex is VetoableException, $"{ex?.GetType().FullName}: {ex?.Message}");
        }
        finally { Q(db => db.Database.ForCleanup().EnsureDeleted()); }
    }

    // ---- U16: complex-type fields are taken back (ADR 0009 §3, ADR 0027: they were refused before) ----

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_complex_type_field_is_taken_back(Provider p)
    {
        var s = new ServiceCollection();
        s.AddDbContext<S3rDb>(dbs.Fresh(p));
        s.AddScoped<S3rActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<S3rDb>(v => v.AddActions<S3rActions>());
        await using var sp = s.BuildServiceProvider();
        T Q<T>(Func<S3rDb, T> f) { using var sc = sp.CreateScope(); return f(sc.ServiceProvider.GetRequiredService<S3rDb>()); }
        Q(db => { db.Database.EnsureCreated(); db.Add(new S3rGadget { Id = 1, Loc = new S3rLoc { City = "Kyiv" } }); return db.SaveChanges(); });
        try
        {
            var v = sp.GetRequiredService<ChangeSetService>();
            var cs = await v.ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call("s3r.move", new { id = 1, city = "Lviv" }), Jordan, InitiatorKind.Human);
            Assert.Equal(ChangeSetStatus.Applied, (await v.ApproveAsync(cs.Id, H("priya"))).Status);
            var revert = await v.ProposeRevertAsync(cs.Id, H("priya"));
            Assert.Equal(ChangeSetStatus.Applied, (await v.ApproveAsync(revert.Id, H("marcus"))).Status);
            Assert.Equal("Kyiv", Q(db => db.Set<S3rGadget>().AsNoTracking().Single().Loc.City));
        }
        finally { Q(db => db.Database.ForCleanup().EnsureDeleted()); }
    }
}

/// <summary>C3: a ChangeSet linked again to another conversation answers the last link, in every store (memory decides the contract).</summary>
[Collection("db")]
public class S3RecheckStoreContractTests(Databases dbs)
{
    public static IEnumerable<object[]> Stores() => [["memory"], ["Sqlite"], ["Postgres"], ["SqlServer"]];

    [Theory, MemberData(nameof(Stores))]
    public async Task A_second_link_of_one_change_is_the_one_found(string kind)
    {
        IAgentConversationStore store;
        ServiceProvider? sp = null;
        if (kind == "memory") store = new InMemoryAgentConversationStore();
        else
        {
            var use = dbs.Fresh(Enum.Parse<Provider>(kind));
            var s = new ServiceCollection();
            s.AddDbContext<AgentDb>(o => use(o));
            s.AddVetoableAgentStore<AgentDb>();
            sp = s.BuildServiceProvider();
            using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<AgentDb>().Database.EnsureCreated();
            store = sp.GetRequiredService<IAgentConversationStore>();
        }
        try
        {
            var cs = Guid.NewGuid();
            await store.LinkAsync(cs, "c1", default);
            await store.LinkAsync(cs, "c2", default);
            Assert.Equal("c2", await store.FindByChangeSetAsync(cs, default));
        }
        finally { if (sp is not null) await sp.DisposeAsync(); }
    }
}

/// <summary>Freeze is the finance team's; its compensation unfreeze is ops1's and fin1's (both rights are needed to decide on it).</summary>
public sealed class S3rCompensationAuth : IVetoableAuthorizer
{
    public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(cs.Action.ActionName switch
    {
        "u.freeze" => p.Id is "fin1" or "fin2" or "fin3",
        "u.unfreeze" => p.Id is "fin1" or "ops1",
        BuiltInActionNames.UpdateFields => p.Id is "fin1" or "fin2",
        _ => p.Id is "mgr1" or "mgr2",
    });
}

public class S3RecheckDecisionTests
{
    private static Principal H(string id) => Principal.Human(id);

    private static async Task<(Shop, ChangeSet Revert)> PendingRevertOfFinance(bool autoApply = true)
    {
        var shop = new Shop(autoApply, extra: s => s.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(new S3ByAction())));
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call(BuiltInActionNames.UpdateFields,
            new { entity = "Order", key = "1048", fields = new { Status = "Lost" } }), H("jordan"), InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, H("fin1"));
        if (!autoApply) await shop.Vetoable.ApplyAsync(cs.Id, H("fin1"));
        return (shop, await shop.Vetoable.ProposeRevertAsync(cs.Id, H("fin2")));
    }

    [Fact]
    public async Task Only_people_with_the_right_over_the_original_reject_a_revert()
    {
        var (shop, revert) = await PendingRevertOfFinance();
        await using var _ = shop;
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.RejectAsync(revert.Id, H("mgr1"), "no"));
        Assert.Equal(ChangeSetStatus.Rejected, (await shop.Vetoable.RejectAsync(revert.Id, H("fin1"), "no")).Status);
    }

    [Fact]
    public async Task Only_people_with_the_right_over_the_original_apply_a_revert()
    {
        var (shop, revert) = await PendingRevertOfFinance(autoApply: false);
        await using var _ = shop;
        Assert.Equal(ChangeSetStatus.Approved, (await shop.Vetoable.ApproveAsync(revert.Id, H("fin1"))).Status);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApplyAsync(revert.Id, H("mgr1")));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApplyAsync(revert.Id, H("fin1"))).Status);
    }

    [Fact]
    public async Task A_compensation_is_decided_by_people_with_both_rights()
    {
        await using var shop = new Shop(true, extra: s => { s.AddScoped<UndoActions>(); s.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(new S3rCompensationAuth())); },
            configureVetoable: v => v.AddActions<UndoActions>());
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("u.freeze", new { orderId = 1048 }), H("jordan"), InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, H("fin1"))).Status);
        var revert = await shop.Vetoable.ProposeRevertAsync(cs.Id, H("fin2"));
        Assert.Equal("u.unfreeze", revert.Action.ActionName);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(revert.Id, H("fin3"))); // original only
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(revert.Id, H("ops1"))); // compensation only
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(revert.Id, H("fin1"))).Status);
    }
}
