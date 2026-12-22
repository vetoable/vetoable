using Microsoft.Extensions.Logging.Abstractions;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Tests;

/// <summary>Design task 2: idle cells expire after 60 minutes (410), the 301st cell evicts the one used longest ago.</summary>
public sealed class CellRegistryTests
{
    private static CellRegistry Registry(ManualClock clock, int max = 300) =>
        new(CellTestKit.Factory(clock), clock, new SandboxOptions { MaxCells = max, IdleMinutes = 60 }, NullLogger<CellRegistry>.Instance);

    [Fact]
    public async Task A_cell_idle_for_61_minutes_is_gone_and_used_ones_stay()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        await using var cells = Registry(clock);
        var idle = await cells.CreateAsync();
        var used = await cells.CreateAsync();
        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.IsType<CellLookup.Found>(await cells.FindAsync(used.Id)); // touched at 59 minutes
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.IsType<CellLookup.Gone>(await cells.FindAsync(idle.Id));
        Assert.IsType<CellLookup.Found>(await cells.FindAsync(used.Id));
        Assert.True(idle.Events.Closed);
        Assert.Equal(1, cells.Count);
    }

    /// <summary>QA M3: a cell this process never had (the host restarted: cells live in memory) is gone for another reason.</summary>
    [Fact]
    public async Task A_cell_never_seen_here_is_gone_because_the_sandbox_restarted_and_a_removed_one_says_why()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        await using var cells = Registry(clock);
        Assert.Equal("restarted", Assert.IsType<CellLookup.Gone>(await cells.FindAsync("a-cell-from-before-the-restart")).Reason);
        var cell = await cells.CreateAsync();
        await cells.RemoveAsync(cell.Id, "reset");
        Assert.Equal("reset", Assert.IsType<CellLookup.Gone>(await cells.FindAsync(cell.Id)).Reason);
    }

    [Fact]
    public async Task The_sweep_frees_an_abandoned_cell_without_a_request()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        await using var cells = Registry(clock);
        await cells.CreateAsync();
        clock.Advance(TimeSpan.FromMinutes(61));
        await cells.SweepAsync();
        Assert.Equal(0, cells.Count);
    }

    [Fact]
    public async Task When_full_the_cell_used_longest_ago_makes_room()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        await using var cells = Registry(clock, max: 3);
        var first = await cells.CreateAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        var second = await cells.CreateAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        var third = await cells.CreateAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        await cells.FindAsync(first.Id); // the first is used again: the second is now the oldest
        var fourth = await cells.CreateAsync();

        Assert.Equal(3, cells.Count);
        Assert.IsType<CellLookup.Gone>(await cells.FindAsync(second.Id));
        foreach (var c in new[] { first, third, fourth }) Assert.IsType<CellLookup.Found>(await cells.FindAsync(c.Id));
    }

    [Fact]
    public async Task Three_hundred_cells_then_one_more_evicts_exactly_one()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        await using var cells = Registry(clock);
        Cell? oldest = null;
        for (var i = 0; i < 300; i++)
        {
            var c = await cells.CreateAsync();
            oldest ??= c;
            clock.Advance(TimeSpan.FromMilliseconds(10));
        }
        await cells.CreateAsync();
        Assert.Equal(300, cells.Count);
        Assert.IsType<CellLookup.Gone>(await cells.FindAsync(oldest!.Id));
    }
}
