using System.Collections.Concurrent;

namespace Vetoable.Sandbox.Cells;

/// <summary>What a session cookie points to: a live cell, or one that is gone (expired, evicted, reset): 410 for the SPA.</summary>
public abstract record CellLookup
{
    public sealed record Found(Cell Cell) : CellLookup;
    /// <param name="Reason">expired, evicted, reset, closed - or restarted: a cell this process never had (cells live in memory).</param>
    public sealed record Gone(string Reason) : CellLookup;
}

/// <summary>
/// The cells of this replica (design §5): one per visitor, destroyed after IdleMinutes without a request, at most MaxCells;
/// when full, the cell used longest ago makes room. Cells live in memory only: a restart is a clean slate.
/// </summary>
public sealed class CellRegistry(CellFactory factory, TimeProvider clock, SandboxOptions options, ILogger<CellRegistry> log) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Cell> _cells = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _creating = new(1, 1);
    /// <summary>Why each cell this process removed is gone (bounded: the oldest reasons are forgotten first).</summary>
    private readonly ConcurrentDictionary<string, string> _gone = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _goneOrder = new();
    private const int GoneRemembered = 10_000;

    public int Count => _cells.Count;
    private TimeSpan Idle => TimeSpan.FromMinutes(options.IdleMinutes);

    /// <summary>What each cell was replaced by on Reset/Replay, and when: a second reset of the same cell soon after joins it.</summary>
    private readonly ConcurrentDictionary<string, (Lazy<Task<Cell>> Next, DateTimeOffset At)> _replaced = new(StringComparer.Ordinal);
    public static readonly TimeSpan ReplaceWindow = TimeSpan.FromSeconds(10);

    /// <summary>A reset of this cell happened a moment ago: a new reset of it joins that one instead of making another.</summary>
    public bool RecentlyReplaced(string? oldId) =>
        oldId is not null && _replaced.TryGetValue(oldId, out var e) && clock.GetUtcNow() - e.At <= ReplaceWindow;

    /// <summary>
    /// Reset and Replay are idempotent per old cell (QA F1): requests that replace the same cell within ReplaceWindow - two tabs
    /// pressing Replay at once - all get the same new cell. First: this request made it (its tab types the story message).
    /// </summary>
    public async Task<(Cell Cell, bool First)> ReplaceAsync(string? oldId, CancellationToken ct = default)
    {
        if (oldId is null) return (await CreateAsync(ct), true);
        var now = clock.GetUtcNow();
        foreach (var (id, e) in _replaced) if (now - e.At > ReplaceWindow) _replaced.TryRemove(id, out _);
        var mine = new Lazy<Task<Cell>>(() => CreateAsync(CancellationToken.None));
        var entry = _replaced.AddOrUpdate(oldId, _ => (mine, now), (_, e) => now - e.At <= ReplaceWindow ? e : (mine, now));
        var cell = await entry.Next.Value;
        return (cell, ReferenceEquals(entry.Next, mine));
    }

    public async Task<Cell> CreateAsync(CancellationToken ct = default)
    {
        await SweepAsync();
        await _creating.WaitAsync(ct); // one at a time: the cap is checked and kept
        try
        {
            while (_cells.Count >= options.MaxCells
                   && _cells.Values.OrderBy(c => c.LastSeenUtc).FirstOrDefault() is { } oldest)
                await RemoveAsync(oldest.Id, "evicted");
            var cell = await factory.CreateAsync(ct);
            _cells[cell.Id] = cell;
            log.LogInformation("Cell {Cell} created ({Count} live)", cell.Id[..8], _cells.Count);
            return cell;
        }
        finally { _creating.Release(); }
    }

    /// <summary>The cell of a request; using it keeps it alive. A cell idle past the TTL is removed here, not only by the sweep.</summary>
    public async Task<CellLookup> FindAsync(string id)
    {
        if (!_cells.TryGetValue(id, out var cell)) return new CellLookup.Gone(_gone.TryGetValue(id, out var why) ? why : "restarted");
        var now = clock.GetUtcNow();
        if (now - cell.LastSeenUtc > Idle)
        {
            await RemoveAsync(id, "expired");
            return new CellLookup.Gone("expired");
        }
        cell.Touch(now);
        return new CellLookup.Found(cell);
    }

    /// <summary>A live cell without touching it (the sign-in handler only checks that it exists).</summary>
    public bool Exists(string id) => _cells.TryGetValue(id, out var cell) && clock.GetUtcNow() - cell.LastSeenUtc <= Idle;

    public async Task RemoveAsync(string id, string reason)
    {
        if (!_cells.TryRemove(id, out var cell)) return;
        _gone[id] = reason;
        _goneOrder.Enqueue(id);
        while (_goneOrder.Count > GoneRemembered && _goneOrder.TryDequeue(out var old)) _gone.TryRemove(old, out _);
        log.LogInformation("Cell {Cell} {Reason}", id[..Math.Min(8, id.Length)], reason);
        await cell.CloseAsync(reason);
    }

    /// <summary>Removes every cell idle past the TTL (also run every minute by CellSweeper).</summary>
    public async Task SweepAsync()
    {
        var now = clock.GetUtcNow();
        foreach (var cell in _cells.Values.Where(c => now - c.LastSeenUtc > Idle).ToList()) await RemoveAsync(cell.Id, "expired");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var id in _cells.Keys.ToList()) await RemoveAsync(id, "closed");
        _creating.Dispose();
    }
}

/// <summary>Sweeps expired cells every minute, so an abandoned tab's cell does not wait for the next visitor to be freed.</summary>
public sealed class CellSweeper(CellRegistry cells) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) await cells.SweepAsync();
        }
        catch (OperationCanceledException) { }
    }
}
