namespace Vetoable.Core.Tests;

public class ConcurrencyTests
{
    [Fact]
    public async Task Two_people_approving_at_once_apply_exactly_once()
    {
        var h = new Harness(writeDelay: TimeSpan.FromMilliseconds(5));
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);

        var results = await Task.WhenAll(
            Task.Run(() => Try(() => h.Service.ApproveAsync(cs.Id, Harness.Jordan))),
            Task.Run(() => Try(() => h.Service.ApproveAsync(cs.Id, Harness.Priya))));

        Assert.Equal(1, results.Count(ok => ok));
        Assert.Equal(20m, h.Domain.Get(1).Refunded);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Parallel_apply_from_two_instances_applies_once()
    {
        var h = new Harness(autoApply: false, writeDelay: TimeSpan.FromMilliseconds(5));
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 20m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);

        await Task.WhenAll(
            Task.Run(() => Try(() => h.Service.ApplyAsync(cs.Id))),
            Task.Run(() => Try(() => h.Service.ApplyAsync(cs.Id))));

        Assert.Equal(ChangeSetStatus.Applied, (await h.Store.GetAsync(cs.Id, default))!.Status);
        Assert.Equal(1, h.Domain.AppliedMutations);
        await InvariantChecker.AssertAllAsync(h);
    }

    /// <summary>Seeded random sequences from several "tabs". A failing seed is printed in the assertion message.</summary>
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(42)] [InlineData(2027)]
    public async Task Random_parallel_sequences_keep_all_rules(int seed)
    {
        var h = new Harness(autoApply: true, writeDelay: TimeSpan.FromMilliseconds(1));
        var people = new[] { Harness.Jordan, Harness.Priya, Harness.Marcus };
        var ids = new List<Guid>();
        var idsGate = new object();

        async Task Tab(int tab)
        {
            var rnd = new Random(seed * 100 + tab);
            for (var step = 0; step < 40; step++)
            {
                List<Guid> snapshot;
                lock (idsGate) snapshot = ids.ToList();
                var pick = snapshot.Count == 0 ? Guid.Empty : snapshot[rnd.Next(snapshot.Count)];
                var who = people[rnd.Next(people.Length)];
                switch (rnd.Next(7))
                {
                    case 0 or 1:
                        var author = rnd.Next(2) == 0 ? Harness.Agent : who;
                        var category = rnd.Next(2) == 0 ? ActionCategory.Money : ActionCategory.Ordinary;
                        var created = await TryGet(() => h.Service.ProposeAsync(h.Domain.Refund(rnd.Next(1, 6), rnd.Next(1, 30), category), author, InitiatorKind.Agent));
                        if (created is not null) lock (idsGate) ids.Add(created.Id);
                        break;
                    case 2 or 3: await Try(() => h.Service.ApproveAsync(pick, who)); break;
                    case 4: await Try(() => h.Service.RejectAsync(pick, who, "no")); break;
                    case 5: await Try(() => h.Service.ApplyAsync(pick)); break;
                    case 6: h.Domain.TouchDirectly(rnd.Next(1, 6), h.Domain.Get(rnd.Next(1, 6)).Refunded); break;
                }
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(t => Task.Run(() => Tab(t))));
        try { await InvariantChecker.AssertAllAsync(h); }
        catch (Exception ex) { throw new Xunit.Sdk.XunitException($"seed={seed}: {ex.Message}"); }
    }

    private static async Task<bool> Try(Func<Task> action)
    {
        try { await action(); return true; }
        catch (VetoableException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static async Task<ChangeSet?> TryGet(Func<Task<ChangeSet>> action)
    {
        try { return await action(); }
        catch (VetoableException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
}
