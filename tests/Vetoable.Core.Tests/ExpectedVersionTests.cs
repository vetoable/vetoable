namespace Vetoable.Core.Tests;

/// <summary>ADR 0015 §5: a decision on the version the person saw. The service compares it with the version it writes on.</summary>
public class ExpectedVersionTests
{
    private static async Task<(Harness H, ChangeSet Cs)> TwoApprovals(TimeSpan? writeDelay = null)
    {
        var h = new Harness(autoApply: false, writeDelay: writeDelay);
        return (h, await h.Service.ProposeAsync(h.Domain.Refund(1, 20m, ActionCategory.Money), Harness.Agent, InitiatorKind.Agent));
    }

    [Fact]
    public async Task A_decision_on_an_old_version_is_refused_and_writes_nothing()
    {
        var (h, cs) = await TwoApprovals();
        await h.Service.ApproveAsync(cs.Id, Harness.Priya, expectedVersion: cs.Version);
        var ex = await Assert.ThrowsAsync<VersionMismatchException>(() => h.Service.ApproveAsync(cs.Id, Harness.Marcus, expectedVersion: cs.Version));
        Assert.Equal((cs.Version, cs.Version + 1), (ex.Expected, ex.Actual));
        var now = (await h.Store.GetAsync(cs.Id, default))!;
        Assert.Equal(1, now.ApproveCount);
        Assert.Equal(cs.Version + 1, now.Version);
        await Assert.ThrowsAsync<VersionMismatchException>(() => h.Service.RejectAsync(cs.Id, Harness.Marcus, "no", expectedVersion: cs.Version));
        await Assert.ThrowsAsync<VersionMismatchException>(() => h.Service.WithdrawAsync(cs.Id, Harness.Agent, expectedVersion: cs.Version));
        Assert.Equal(cs.Version + 1, (await h.Store.GetAsync(cs.Id, default))!.Version);
    }

    [Fact]
    public async Task Apply_on_an_old_version_is_refused_even_when_it_is_already_applied()
    {
        var (h, cs) = await TwoApprovals();
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        var approved = await h.Service.ApproveAsync(cs.Id, Harness.Marcus);
        await Assert.ThrowsAsync<VersionMismatchException>(() => h.Service.ApplyAsync(cs.Id, Harness.Priya, expectedVersion: cs.Version));
        Assert.Equal(0, h.Domain.AppliedMutations);
        var applied = await h.Service.ApplyAsync(cs.Id, Harness.Priya, expectedVersion: approved.Version);
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        await Assert.ThrowsAsync<VersionMismatchException>(() => h.Service.ApplyAsync(cs.Id, Harness.Marcus, expectedVersion: approved.Version));
        Assert.Equal(1, h.Domain.AppliedMutations);
    }

    [Fact]
    public async Task Two_people_deciding_on_the_same_version_at_once_land_one_decision()
    {
        var (h, cs) = await TwoApprovals(TimeSpan.FromMilliseconds(5));
        var results = await Task.WhenAll(
            Task.Run(() => Try(() => h.Service.ApproveAsync(cs.Id, Harness.Priya, expectedVersion: cs.Version))),
            Task.Run(() => Try(() => h.Service.ApproveAsync(cs.Id, Harness.Marcus, expectedVersion: cs.Version))));
        Assert.Equal(1, results.Count(ok => ok)); // the loser of the CAS is refused, never counted on top
        Assert.Equal(1, (await h.Store.GetAsync(cs.Id, default))!.ApproveCount);
        await InvariantChecker.AssertAllAsync(h);
    }

    private static async Task<bool> Try(Func<Task> act)
    {
        try { await act(); return true; }
        catch (Exception ex) when (ex is VersionMismatchException or ConcurrencyConflictException) { return false; }
    }
}
