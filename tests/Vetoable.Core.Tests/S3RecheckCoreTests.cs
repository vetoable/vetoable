namespace Vetoable.Core.Tests;

/// <summary>Sprint 3 closing recheck: the reference store lists newest first, like the EF store (S3-6).</summary>
public class S3RecheckCoreTests
{
    [Fact]
    public async Task The_memory_store_lists_the_newest_first()
    {
        var h = new Harness();
        var first = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        h.Clock.UtcNow += TimeSpan.FromMinutes(1);
        var second = await h.Service.ProposeAsync(h.Domain.Refund(2, 10m), Harness.Agent, InitiatorKind.Agent);
        Assert.Equal(second.Id, Assert.Single(await h.Store.ListAsync([ChangeSetStatus.Pending], 1, default)).Id);
        Assert.NotEqual(first.Id, second.Id);
    }
}
