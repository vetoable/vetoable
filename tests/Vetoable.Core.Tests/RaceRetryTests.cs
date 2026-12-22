namespace Vetoable.Core.Tests;

/// <summary>ADR 0023: a lost race is tried again at once, at most RaceRetry.Attempts times; then the caller gets the last error.</summary>
public class RaceRetryTests
{
    private sealed class Lost(int n) : Exception($"lost {n}");

    [Fact]
    public async Task It_stops_after_four_attempts_and_rethrows_the_last_error()
    {
        var calls = 0;
        var ex = await Assert.ThrowsAsync<Lost>(() => RaceRetry.RunAsync<int>(() => throw new Lost(++calls), e => e is Lost, default));
        Assert.Equal((4, "lost 4"), (calls, ex.Message));
    }

    [Fact]
    public async Task A_win_on_a_later_attempt_is_the_answer_and_another_error_is_not_retried()
    {
        var calls = 0;
        Assert.Equal(7, await RaceRetry.RunAsync(() => ++calls < 3 ? throw new Lost(calls) : Task.FromResult(7), e => e is Lost, default));
        Assert.Equal(3, calls);
        calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => RaceRetry.RunAsync<int>(() => { calls++; throw new InvalidOperationException(); }, e => e is Lost, default));
        Assert.Equal(1, calls);
    }
}
