// The SQLite cases of tests/Vetoable.Matrix.Tests/FinalDeliveryTests.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;
using Xunit.Abstractions;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>The first call blocks until released, then fails; later calls succeed.</summary>
public sealed class SlowThenFailHandler : IVetoableEffectHandler
{
    public static SemaphoreSlim Started = new(0), Release = new(0);
    private static int _calls;
    public static void Reset() { _calls = 0; Started = new(0); Release = new(0); }
    public string Kind => "slow";
    public async Task HandleAsync(OutboxMessage m, CancellationToken ct)
    {
        if (Interlocked.Increment(ref _calls) == 1) { Started.Release(); await Release.WaitAsync(ct); throw new TimeoutException("late failure"); }
    }
}

[Collection("sqlite-db")]
/// <summary>Final review D1-D3 as regression tests.</summary>
public class FinalDeliveryTests(Databases dbs, ITestOutputHelper output)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private (Shop Shop, MovableClock Clock, Received Got) Host(Provider p, bool autoApply, Action<VetoableBackgroundOptions> o)
    {
        var clock = new MovableClock();
        var got = new Received();
        var shop = new Shop(autoApply, useDatabase: dbs.Fresh(p), extra: s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IVetoableClock>(clock));
            s.AddSingleton(got);
            s.AddScoped<IVetoableEffectHandler, EmailHandler>();
            s.AddScoped<IVetoableEventHandler, EventRecorder>();
            s.AddVetoableBackground<ShopDb>(o);
        });
        return (shop, clock, got);
    }

    /// <summary>App rows (ChangeSetId = Guid.Empty) sort first; a window full of backing-off app rows starves every ChangeSet event.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task D1_backing_off_app_rows_starve_changeset_events(Provider p)
    {
        var (shop, clock, got) = Host(p, autoApply: true, o => o.Batch = 1);
        await using var _ = shop;
        var dispatcher = shop.Services.GetRequiredService<VetoableDispatcher<ShopDb>>();
        shop.Query(db =>
        {
            for (var i = 0; i < 4; i++) db.Set<OutboxRow>().Add(new OutboxRow { Id = $"app:sms{i}", Kind = "sms", Description = "x", PayloadJson = "{}" });
            return db.SaveChanges();
        });
        for (var i = 0; i < 4; i++) await dispatcher.DispatchOnceAsync(default); // each sms fails once and backs off

        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human);
        for (var i = 0; i < 10; i++) await dispatcher.DispatchOnceAsync(default);
        output.WriteLine($"{p}: delivered for the change: {got.Ids.Count(x => x.StartsWith(cs.Id.ToString()))}");
        Assert.Contains(got.Ids, x => x.StartsWith(cs.Id.ToString())); // delivered although the sms rows are backing off
    }

    /// <summary>The sweeper reads N Pending/Approved without order or "due" filter: rows waiting for people fill the window.
    /// Which rows fill it depends on the provider's plan (PG and SQL Server happened to return the old one first; SQLite did not).</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task D2_sweeper_expires_what_is_due_whatever_else_waits(Provider p)
    {
        var (shop, clock, _) = Host(p, autoApply: false, o => o.Batch = 2);
        await using var _ = shop;
        var start = clock.UtcNow;
        var old = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "old" }), Jordan, InitiatorKind.Human);
        clock.UtcNow = start.AddDays(6);
        for (var i = 0; i < 3; i++)
        {
            var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = $"u{i}", role = "r" }), Jordan, InitiatorKind.Human);
            await shop.Vetoable.ApproveAsync(cs.Id, Priya); // Approved, waiting for a person to press apply
        }
        clock.UtcNow = start.AddDays(8); // "old" is past its TTL, the three are not
        var sweeper = shop.Services.GetRequiredService<VetoableSweeper>();
        for (var i = 0; i < 5; i++) await sweeper.SweepOnceAsync(default);
        var status = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(old.Id, default))!.Status;
        output.WriteLine($"{p}: old = {status}");
        Assert.Equal(ChangeSetStatus.Expired, status);
    }

    /// <summary>A poisoned event becomes a new event row, which poisons again: an unbounded chain (v2 check 0005 p.6).</summary>
    [Fact]
    public async Task D3_an_event_nobody_can_deliver_is_poisoned_once_without_a_chain()
    {
        var (shop, clock, got) = Host(Provider.Sqlite, autoApply: true, o => o.MaxAttempts = 1);
        await using var _ = shop;
        got.FailEventsLeft = int.MaxValue;
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human);
        var dispatcher = shop.Services.GetRequiredService<VetoableDispatcher<ShopDb>>();
        for (var i = 0; i < 4; i++) { await dispatcher.DispatchOnceAsync(default); clock.UtcNow = clock.UtcNow.AddHours(2); }
        var ids = shop.Query(db => db.Set<OutboxRow>().Select(o => o.Id).ToList());
        output.WriteLine(string.Join("\n", ids));
        Assert.DoesNotContain(ids, id => id.EndsWith(":poisoned"));
        Assert.Contains(shop.Query(db => db.Set<OutboxRow>().ToList()), o => o.State == OutboxState.Poison);
    }

    /// <summary>D5: the event of a version is delivered before that version's effects, on every provider (no collation dependence).</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task D5_the_event_goes_before_its_effects(Provider p)
    {
        var (shop, _, got) = Host(p, autoApply: true, _ => { });
        await using var __ = shop;
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        var applied = await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"));
        var dispatcher = shop.Services.GetRequiredService<VetoableDispatcher<ShopDb>>();
        while (await dispatcher.DispatchOnceAsync(default) > 0) { }
        var order = got.Ids.ToList();
        Assert.True(order.IndexOf($"{cs.Id}:{applied.Version}") < order.FindIndex(i => i.StartsWith(cs.Id.ToString("N"))), string.Join(",", order));
    }

    /// <summary>D4: a dispatcher whose lease ran out must not overwrite what another dispatcher did with the row.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task D4_an_expired_lease_cannot_undo_another_dispatchers_delivery(Provider p)
    {
        SlowThenFailHandler.Reset();
        var clock = new MovableClock();
        await using var shop = new Shop(useDatabase: dbs.Fresh(p), extra: s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IVetoableClock>(clock));
            s.AddScoped<IVetoableEffectHandler, SlowThenFailHandler>();
            s.AddVetoableBackground<ShopDb>(o => o.Lease = TimeSpan.FromMinutes(1));
        });
        shop.Query(db => { db.Set<OutboxRow>().Add(new OutboxRow { Id = "app:slow", Kind = "slow", Description = "x", PayloadJson = "{}" }); return db.SaveChanges(); });
        var first = shop.Services.GetRequiredService<VetoableDispatcher<ShopDb>>();
        var second = new VetoableDispatcher<ShopDb>(shop.Services.GetRequiredService<IServiceScopeFactory>(), clock, shop.Services.GetRequiredService<VetoableBackgroundOptions>());

        var slow = Task.Run(() => first.DispatchOnceAsync(default));
        await SlowThenFailHandler.Started.WaitAsync();
        clock.UtcNow = clock.UtcNow.AddMinutes(5);           // the first lease ran out
        Assert.Equal(1, await second.DispatchOnceAsync(default)); // the second delivers
        SlowThenFailHandler.Release.Release();                // the first fails late
        await slow;

        Assert.Equal(OutboxState.Done, shop.Query(db => db.Set<OutboxRow>().Single(o => o.Id == "app:slow").State));
    }
}
