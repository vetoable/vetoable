// The SQLite cases of tests/Vetoable.Matrix.Tests/DeliveryOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

public sealed class MovableClock : IVetoableClock
{
    public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Received
{
    public ConcurrentQueue<string> Ids { get; } = new();
    public int FailEventsLeft;
}

public sealed class EmailHandler(Received r) : IVetoableEffectHandler
{
    public string Kind => "email";
    public Task HandleAsync(OutboxMessage m, CancellationToken ct) { r.Ids.Enqueue(m.Id); return Task.CompletedTask; }
}

public sealed class EventRecorder(Received r) : IVetoableEventHandler
{
    public Task HandleAsync(OutboxMessage m, CancellationToken ct)
    {
        if (Interlocked.Decrement(ref r.FailEventsLeft) >= 0) throw new TimeoutException("subscriber down");
        r.Ids.Enqueue(m.Id);
        return Task.CompletedTask;
    }
}

/// <summary>ADR 0005 §2-§3 on every provider: the dispatcher and the sweeper.</summary>
[Collection("sqlite-db")]
public class DeliveryOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private (Shop Shop, MovableClock Clock, Received Got) Host(Provider p, bool autoApply = true, int maxAttempts = 8)
    {
        var clock = new MovableClock();
        var got = new Received();
        var shop = new Shop(autoApply, useDatabase: dbs.Fresh(p), extra: s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IVetoableClock>(clock));
            s.AddSingleton(got);
            s.AddScoped<IVetoableEffectHandler, EmailHandler>();
            s.AddScoped<IVetoableEventHandler, EventRecorder>();
            s.AddVetoableBackground<ShopDb>(o => o.MaxAttempts = maxAttempts);
        });
        return (shop, clock, got);
    }

    private static VetoableDispatcher<ShopDb> Dispatcher(Shop s) => s.Services.GetRequiredService<VetoableDispatcher<ShopDb>>();

    private static async Task<ChangeSet> ApplyRefund(Shop s)
    {
        var cs = await s.Vetoable.ProposeAsync(s.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" }), Jordan, InitiatorKind.Human);
        await s.Vetoable.ApproveAsync(cs.Id, Priya);
        return await s.Vetoable.ApproveAsync(cs.Id, Marcus);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Effects_and_events_are_delivered_once_and_in_order(Provider p)
    {
        var (shop, _, got) = Host(p);
        await using var _ = shop;
        var cs = await ApplyRefund(shop);

        while (await Dispatcher(shop).DispatchOnceAsync(default) > 0) { }
        await Dispatcher(shop).DispatchOnceAsync(default);

        var events = got.Ids.Where(i => i.StartsWith(cs.Id.ToString())).ToList();
        Assert.Equal(Enumerable.Range(1, (int)cs.Version).Select(v => $"{cs.Id}:{v}"), events);
        Assert.Single(got.Ids, i => i.StartsWith(cs.Id.ToString("N")));        // the email, once
        Assert.All(shop.Query(db => db.Set<OutboxRow>().ToList()), o => Assert.Equal(OutboxState.Done, o.State));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_failing_event_holds_back_the_later_events_of_the_same_change(Provider p)
    {
        var (shop, clock, got) = Host(p);
        await using var _ = shop;
        got.FailEventsLeft = 1; // the first event fails once
        var cs = await ApplyRefund(shop);

        await Dispatcher(shop).DispatchOnceAsync(default);
        Assert.DoesNotContain(got.Ids, i => i.StartsWith(cs.Id + ":")); // v1 failed, v2+ must wait behind it

        clock.UtcNow = clock.UtcNow.AddMinutes(5);
        while (await Dispatcher(shop).DispatchOnceAsync(default) > 0) { }
        Assert.Equal(Enumerable.Range(1, (int)cs.Version).Select(v => $"{cs.Id}:{v}"), got.Ids.Where(i => i.StartsWith(cs.Id + ":")));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task An_effect_nobody_can_deliver_ends_in_poison_with_an_event(Provider p)
    {
        var (shop, clock, _) = Host(p, maxAttempts: 2);
        await using var __ = shop;
        shop.Query(db => { db.Set<OutboxRow>().Add(new OutboxRow { Id = "app:sms1", Kind = "sms", Description = "x", PayloadJson = "{}" }); return db.SaveChanges(); });

        await Dispatcher(shop).DispatchOnceAsync(default);
        clock.UtcNow = clock.UtcNow.AddHours(2);
        await Dispatcher(shop).DispatchOnceAsync(default);

        Assert.Equal(OutboxState.Poison, shop.Query(db => db.Set<OutboxRow>().Single(o => o.Id == "app:sms1").State));
        Assert.Equal("vetoable.effect.poisoned", shop.Query(db => db.Set<OutboxRow>().Single(o => o.Id == "app:sms1:poisoned").Description));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Two_dispatchers_deliver_each_row_once(Provider p)
    {
        var (shop, _, got) = Host(p);
        await using var _ = shop;
        shop.Query(db =>
        {
            for (var i = 0; i < 20; i++) db.Set<OutboxRow>().Add(new OutboxRow { Id = $"app:{i}", Kind = "email", Description = "x", PayloadJson = "{}" });
            return db.SaveChanges();
        });
        var other = new VetoableDispatcher<ShopDb>(shop.Services.GetRequiredService<IServiceScopeFactory>(),
            shop.Services.GetRequiredService<IVetoableClock>(), shop.Services.GetRequiredService<VetoableBackgroundOptions>());

        await Task.WhenAll(Task.Run(() => Dispatcher(shop).DispatchOnceAsync(default)), Task.Run(() => other.DispatchOnceAsync(default)));
        while (await Dispatcher(shop).DispatchOnceAsync(default) > 0) { }

        Assert.Equal(20, got.Ids.Count(i => i.StartsWith("app:")));
        Assert.Equal(20, got.Ids.Where(i => i.StartsWith("app:")).Distinct().Count());
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Sweeper_expires_finishes_after_a_crash_and_leaves_manual_applies_alone(Provider p)
    {
        var (shop, clock, _) = Host(p, autoApply: false);
        await using var _ = shop;
        var sweeper = shop.Services.GetRequiredService<VetoableSweeper>();
        var store = shop.Services.GetRequiredService<IChangeSetStore>();

        // Approved, waiting for a person to press apply: left alone.
        var manual = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "n" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(manual.Id, Priya);

        // Approved with auto-apply, but the process died before applying: the sweeper finishes it.
        var crashed = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human);
        crashed = await shop.Vetoable.ApproveAsync(crashed.Id, Priya);
        // Written as the library writes a scheduled apply: an entry it does not know would stop the apply (ADR 0029 §9).
        var marked = crashed with { Version = crashed.Version + 1, ApplyRequested = true };
        Assert.True(await store.TryUpdateAsync(marked, crashed.Version, new AuditDraft(crashed.Id, "ApplyRetryScheduled", "vetoable:system", clock.UtcNow, AuditPayload.Retry(0, "crashed")), [], default));

        await sweeper.SweepOnceAsync(default);
        Assert.Equal(ChangeSetStatus.Approved, (await store.GetAsync(manual.Id, default))!.Status);
        Assert.Equal(ChangeSetStatus.Applied, (await store.GetAsync(crashed.Id, default))!.Status);

        // Past TTL: expired.
        clock.UtcNow = clock.UtcNow.AddDays(30);
        await sweeper.SweepOnceAsync(default);
        Assert.Equal(ChangeSetStatus.Expired, (await store.GetAsync(manual.Id, default))!.Status);
    }
}
