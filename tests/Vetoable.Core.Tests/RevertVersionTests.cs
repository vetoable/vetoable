namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0015 §5, review B-1: a revert is proposed on the version of the original the person saw, and the original is marked in
/// the same write as the revert is inserted - nothing slips in between the check and the write.
/// </summary>
public class RevertVersionTests
{
    /// <summary>While the first revert is being planned (after its version check), someone else takes the same change back.</summary>
    private sealed class MeanwhileAnotherRevert(TestDomain domain) : IRevertPlanner
    {
        public Func<ChangeSet, Task>? Meanwhile { get; set; }
        private int _next = 2;

        public ActionCall Plan(ChangeSet original)
        {
            if (Meanwhile is { } other) { Meanwhile = null; other(original).GetAwaiter().GetResult(); }
            return domain.Refund(_next++, 1m);
        }
    }

    private static async Task<(Harness H, MeanwhileAnotherRevert Planner, ChangeSet Applied)> Applied()
    {
        var domain = new TestDomain();
        var planner = new MeanwhileAnotherRevert(domain);
        var h = new Harness(revertPlanner: planner);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        var applied = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        return (h, planner, applied);
    }

    [Fact]
    public async Task Two_people_reverting_from_one_screen_make_one_revert()
    {
        var (h, planner, applied) = await Applied();
        ChangeSet? first = null;
        planner.Meanwhile = async _ => first = await h.Service.ProposeRevertAsync(applied.Id, Harness.Marcus, expectedVersion: applied.Version);
        var ex = await Assert.ThrowsAsync<VersionMismatchException>(() => h.Service.ProposeRevertAsync(applied.Id, Harness.Priya, expectedVersion: applied.Version));
        Assert.Equal((applied.Version, applied.Version + 1), (ex.Expected, ex.Actual));

        Assert.NotNull(first);
        Assert.Equal([first!.Id], h.Store.All().Where(c => c.RevertOf == applied.Id).Select(c => c.Id)); // one revert, not two
        var original = (await h.Store.GetAsync(applied.Id, default))!;
        Assert.Equal((ChangeSetStatus.Applied, applied.Version + 1), (original.Status, original.Version)); // marked, still applied
        var chain = await h.Store.GetAuditAsync(default);
        Assert.Equal("RevertProposed", chain.Last(e => e.ChangeSetId == applied.Id).Event);
        Assert.Null(AuditChain.Verify(original, chain)); // one entry per version, as always
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Without_If_Match_a_revert_that_loses_the_race_is_a_conflict_and_writes_nothing()
    {
        var (h, planner, applied) = await Applied();
        planner.Meanwhile = _ => h.Service.ProposeRevertAsync(applied.Id, Harness.Marcus);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => h.Service.ProposeRevertAsync(applied.Id, Harness.Priya));
        Assert.Single(h.Store.All(), c => c.RevertOf == applied.Id);
    }

    [Fact]
    public async Task A_revert_after_another_one_needs_the_new_version()
    {
        var (h, _, applied) = await Applied();
        var first = await h.Service.ProposeRevertAsync(applied.Id, Harness.Marcus, expectedVersion: applied.Version);
        await Assert.ThrowsAsync<VersionMismatchException>(() => h.Service.ProposeRevertAsync(applied.Id, Harness.Priya, expectedVersion: applied.Version));
        var second = await h.Service.ProposeRevertAsync(applied.Id, Harness.Priya, expectedVersion: applied.Version + 1); // seen it: allowed
        Assert.NotEqual(first.Id, second.Id);
    }
}
