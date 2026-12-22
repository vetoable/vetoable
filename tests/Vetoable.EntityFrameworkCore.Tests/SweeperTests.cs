using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0005 §3, W1, D2: the sweeper moves only what is due - a change past its time to Expired, an approved change whose apply
/// was asked for and whose retry time came to Applied - and one change's failure is that change's attempt, never the batch's.
/// </summary>
public class SweeperTests
{
    private sealed class Clock : IVetoableClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    /// <summary>The shop's rights, except that rights checks fail while <see cref="Broken"/> (a user directory that is down).</summary>
    private sealed class FlakyAuth(AllowAll inner) : IVetoableAuthorizer
    {
        public bool Broken { get; set; }
        private Task<bool> Or(Task<bool> ok) => Broken ? throw new InvalidOperationException("directory down") : ok;
        public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Or(inner.CanReadAsync(p, entity, ct));
        public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) => Or(inner.CanUseActionAsync(p, action, ct));
        public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Or(inner.CanProposeAsync(p, a, ct));
        public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Or(inner.CanApproveAsync(p, cs, ct));
    }

    private sealed class Rig : IAsyncDisposable
    {
        public Clock Clock { get; } = new();
        public Shop Shop { get; }
        public FlakyAuth Auth { get; }
        public VetoableSweeper Sweeper => Shop.Services.GetRequiredService<VetoableSweeper>();

        public Rig(int batch = 100)
        {
            Auth = null!;
            FlakyAuth? auth = null;
            Shop = new Shop(autoApply: false, extra: s =>
            {
                s.AddSingleton<IVetoableClock>(Clock);
                s.AddSingleton<IVetoableAuthorizer>(sp => auth = new FlakyAuth(new AllowAll()));
                s.AddVetoableBackground<ShopDb>(o => o.Batch = batch);
            });
            _ = Shop.Services.GetRequiredService<IVetoableAuthorizer>();
            Auth = auth!;
        }

        public async Task<ChangeSet> Propose(int order) => await Shop.Vetoable.ProposeAsync(
            Shop.Actions.Call("orders.hold", new { orderId = order, note = "x" }), Principal.Human("jordan"), InitiatorKind.Human);

        /// <summary>Approved, and its apply asked for once already (it failed once): due again two seconds later.</summary>
        public async Task<ChangeSet> ApplyAsked(int order)
        {
            var cs = await Shop.Vetoable.ApproveAsync((await Propose(order)).Id, Principal.Human("priya"));
            return await Shop.Vetoable.RecordFailedAttemptAsync(cs.Id, new TimeoutException());
        }

        public async Task<ChangeSet> Get(Guid id) => (await Shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default))!;

        public ValueTask DisposeAsync() => Shop.DisposeAsync();
    }

    [Fact]
    public async Task A_change_past_its_time_expires_and_one_still_in_time_waits()
    {
        await using var rig = new Rig();
        var old = await rig.Propose(1048);
        rig.Clock.UtcNow = old.ExpiresAtUtc;
        var young = await rig.Propose(1049);
        Assert.Equal(1, await rig.Sweeper.SweepOnceAsync(default));
        Assert.Equal((ChangeSetStatus.Expired, StatusReasons.Expired), ((await rig.Get(old.Id)).Status, (await rig.Get(old.Id)).StatusReason));
        Assert.Equal(ChangeSetStatus.Pending, (await rig.Get(young.Id)).Status);
        Assert.Equal(0, await rig.Sweeper.SweepOnceAsync(default));
    }

    [Fact]
    public async Task An_asked_for_apply_runs_when_its_retry_time_comes()
    {
        await using var rig = new Rig();
        var cs = await rig.ApplyAsked(1048);
        var waiting = await rig.Shop.Vetoable.ApproveAsync((await rig.Propose(1049)).Id, Principal.Human("priya")); // nobody asked to apply it
        Assert.Equal(0, await rig.Sweeper.SweepOnceAsync(default));
        rig.Clock.UtcNow = cs.NextAttemptAtUtc!.Value;
        Assert.Equal(1, await rig.Sweeper.SweepOnceAsync(default));
        Assert.Equal(ChangeSetStatus.Applied, (await rig.Get(cs.Id)).Status);
        Assert.Equal("OnHold", rig.Shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        Assert.Equal(ChangeSetStatus.Approved, (await rig.Get(waiting.Id)).Status);
    }

    [Fact]
    public async Task A_change_that_fails_unexpectedly_counts_an_attempt_and_the_batch_goes_on()
    {
        await using var rig = new Rig();
        var a = await rig.ApplyAsked(1048);
        var b = await rig.ApplyAsked(1049);
        rig.Clock.UtcNow = b.NextAttemptAtUtc!.Value;
        rig.Auth.Broken = true;
        Assert.Equal(2, await rig.Sweeper.SweepOnceAsync(default));
        rig.Auth.Broken = false;
        foreach (var id in new[] { a.Id, b.Id })
        {
            var now = await rig.Get(id);
            Assert.Equal((ChangeSetStatus.Approved, 2, true), (now.Status, now.Attempts, now.ReasonForPeopleOnly));
            Assert.Equal("Unexpected error (InvalidOperationException); see the application log.", now.StatusReason);
        }
    }

    [Fact]
    public async Task A_batch_moves_at_most_its_size_oldest_deadline_first()
    {
        await using var rig = new Rig(batch: 1);
        var first = await rig.Propose(1048);
        rig.Clock.UtcNow += TimeSpan.FromMinutes(1);
        var second = await rig.Propose(1049);
        rig.Clock.UtcNow = second.ExpiresAtUtc;
        Assert.Equal(1, await rig.Sweeper.SweepOnceAsync(default));
        Assert.Equal((ChangeSetStatus.Expired, ChangeSetStatus.Pending), ((await rig.Get(first.Id)).Status, (await rig.Get(second.Id)).Status));
        Assert.Equal(1, await rig.Sweeper.SweepOnceAsync(default));
        Assert.Equal(ChangeSetStatus.Expired, (await rig.Get(second.Id)).Status);
    }
}
