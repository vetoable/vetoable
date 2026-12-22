using NorthwindOps;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.Sandbox.Cells;

/// <summary>
/// The cell's background delivery: the library's own dispatcher and sweeper, run in rounds. A request that wrote something
/// nudges it, so a complaint reaches the assistant and an approval reaches the streams at once; otherwise it looks every few
/// seconds (expiry, retries). A round repeats while it moved something: delivering the complaint runs the assistant, whose
/// proposal writes events that the next round delivers.
/// </summary>
public sealed class CellPump(VetoableDispatcher<OpsContext> dispatcher, VetoableSweeper sweeper, Func<CancellationToken, Task> afterRound, TimeSpan idle)
{
    private readonly SemaphoreSlim _nudge = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;

    public void Start() => _loop = Task.Run(() => LoopAsync(_stop.Token));

    public void Nudge()
    {
        try { if (_nudge.CurrentCount == 0) _nudge.Release(); }
        catch (SemaphoreFullException) { } // already nudged
        catch (ObjectDisposedException) { } // the cell is gone
    }

    /// <summary>One pass until nothing moves (tests call it to wait for the cell to settle).</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        for (var round = 0; round < 20; round++)
        {
            var moved = await dispatcher.DispatchOnceAsync(ct) + await sweeper.SweepOnceAsync(ct);
            await afterRound(ct);
            if (moved == 0) return;
        }
    }

    private async Task LoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await _nudge.WaitAsync(idle, stop);
                await RunOnceAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception) { /* a failed round; the dispatcher retries its rows with backoff */ }
        }
    }

    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        try { await _loop; } catch (OperationCanceledException) { }
        _stop.Dispose();
        _nudge.Dispose();
    }
}
