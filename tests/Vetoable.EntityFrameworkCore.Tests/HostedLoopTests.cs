namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>Final review 3, W2/D6: a round's timeout is not the host's stop.</summary>
public class HostedLoopTests
{
    [Fact]
    public async Task A_TaskCanceledException_of_a_round_is_a_failed_round_and_the_loop_goes_on()
    {
        var rounds = 0;
        using var stop = new CancellationTokenSource();
        var loop = HostedLoop.RunAsync(_ =>
        {
            if (++rounds >= 3) stop.Cancel();
            throw new TaskCanceledException("HttpClient.Timeout elapsed");
        }, TimeSpan.FromMilliseconds(1), stop.Token);
        await loop.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, rounds);
    }

    [Fact]
    public async Task The_hosts_stop_ends_the_loop()
    {
        using var stop = new CancellationTokenSource();
        var loop = HostedLoop.RunAsync(ct => Task.Delay(Timeout.Infinite, ct), TimeSpan.FromMilliseconds(1), stop.Token);
        stop.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(loop.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task An_ordinary_exception_while_the_host_stops_ends_the_loop_quietly()
    {
        using var stop = new CancellationTokenSource();
        var loop = HostedLoop.RunAsync(_ => { stop.Cancel(); throw new InvalidOperationException("database gone during shutdown"); },
            TimeSpan.FromMilliseconds(1), stop.Token);
        await loop.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(loop.IsCompletedSuccessfully);
    }
}
