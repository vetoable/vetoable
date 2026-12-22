using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;

namespace Vetoable.Sandbox.Cells;

/// <summary>
/// One visitor's copy of the shop (design §5 "Isolation"): its own service provider, built by the same AddNorthwindOps() and
/// AddVetoable&lt;OpsContext&gt;() as the dev sample, on its own in-memory SQLite database that lives as long as the cell holds
/// a connection open. Nothing is shared between cells, so nobody sees another visitor's text.
/// </summary>
public sealed class Cell : IAsyncDisposable
{
    private readonly SqliteConnection _keepAlive;
    private readonly IReadOnlyList<IHostedService> _hosted;
    private long _lastSeenTicks;
    private readonly LinkedList<StreamSlot> _streams = new();

    internal Cell(string id, DateTimeOffset now, IServiceProvider services, SqliteConnection keepAlive, CellParts parts, IReadOnlyList<IHostedService> hosted)
    {
        Id = id;
        CreatedAtUtc = now;
        _lastSeenTicks = now.UtcTicks;
        Services = services;
        _keepAlive = keepAlive;
        Events = parts.Events;
        Feed = parts.Feed;
        Agent = parts.Agent;
        Orders = parts.Orders;
        Pump = parts.Pump!;
        _hosted = hosted;
    }

    public string Id { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public IServiceProvider Services { get; }
    public CellEvents Events { get; }
    public CellFeed Feed { get; }
    public CellAgent Agent { get; }
    /// <summary>One chat message at a time per cell: the "already" check and the filing cannot race (QA F1).</summary>
    public SemaphoreSlim ChatGate { get; } = new(1, 1);
    public CellOrders Orders { get; }
    public CellPump Pump { get; }
    public string ConnectionString => _keepAlive.ConnectionString;

    public DateTimeOffset LastSeenUtc => new(Interlocked.Read(ref _lastSeenTicks), TimeSpan.Zero);
    public void Touch(DateTimeOffset now) => Interlocked.Exchange(ref _lastSeenTicks, now.UtcTicks);

    /// <summary>
    /// A new stream of this cell. At most <paramref name="max"/> stay open: one more tab takes over, and the oldest stream is
    /// superseded (its slot's token fires; the stream says so and ends). Newest tab wins, so a visitor's current tab always works.
    /// </summary>
    /// <param name="tab">The tab's own id (the SPA sends one per page): its new stream replaces its old one - a tab that
    /// reconnects (after a Replay, a network blip) is still one tab and never pauses another (CI flake under throttling).</param>
    public StreamSlot OpenStream(int max, string? tab = null)
    {
        var slot = new StreamSlot(tab);
        StreamSlot? oldest = null;
        var replaced = new List<StreamSlot>();
        lock (_streams)
        {
            if (tab is not null)
                for (var n = _streams.First; n is not null;)
                {
                    var next = n.Next;
                    if (n.Value.Tab == tab) { replaced.Add(n.Value); _streams.Remove(n); }
                    n = next;
                }
            _streams.AddLast(slot);
            if (_streams.Count > max)
            {
                oldest = _streams.First!.Value;
                _streams.RemoveFirst();
            }
        }
        foreach (var r in replaced) r.Replace();
        oldest?.Supersede();
        return slot;
    }

    public void CloseStream(StreamSlot slot)
    {
        lock (_streams) _streams.Remove(slot);
        slot.Dispose();
    }

    public int OpenStreams { get { lock (_streams) return _streams.Count; } }

    private int _inFlight;

    /// <summary>
    /// A request using the cell's services. Closing waits for these (a few seconds at most), so a read that started just before
    /// a reset or an expiry finishes on the old data instead of failing with a disposed provider (500 under load).
    /// </summary>
    public IDisposable Use()
    {
        Interlocked.Increment(ref _inFlight);
        return new Lease(this);
    }

    private sealed class Lease(Cell cell) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Decrement(ref cell._inFlight);
        }
    }

    /// <summary>Something was written: deliver it now rather than at the next idle round.</summary>
    public void Nudge() => Pump.Nudge();

    /// <summary>Ends the cell: streams hear why, background work stops, the database disappears with its last connection.</summary>
    public async Task CloseAsync(string reason)
    {
        Events.Close(reason);
        await DisposeAsync();
    }

    private int _disposed;
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        if (!Events.Closed) Events.Close("closed");
        for (var waited = 0; Volatile.Read(ref _inFlight) > 0 && waited < 5000; waited += 20) await Task.Delay(20);
        await Pump.StopAsync();
        foreach (var h in _hosted.Reverse()) await h.StopAsync(CancellationToken.None);
        if (Services is IAsyncDisposable d) await d.DisposeAsync();
        SqliteConnection.ClearPool(_keepAlive);
        await _keepAlive.DisposeAsync();
    }
}

/// <summary>The cell's own objects, made before its service provider so the registrations can hand them to the shop.</summary>
internal sealed class CellParts(TimeProvider clock)
{
    public CellEvents Events { get; } = new();
    public CellFeed Feed => _feed ??= new CellFeed(Events, clock);
    public CellAgent Agent => _agent ??= new CellAgent(Feed);
    public CellOrders Orders => _orders ??= new CellOrders(Events);
    public CellHistory History => _history ??= new CellHistory(Events);
    public CellPump? Pump { get; set; }
    private CellFeed? _feed;
    private CellAgent? _agent;
    private CellOrders? _orders;
    private CellHistory? _history;
}

/// <summary>One open stream of a cell; Superseded fires when a newer tab takes its place.</summary>
public sealed class StreamSlot(string? tab = null) : IDisposable
{
    private readonly CancellationTokenSource _superseded = new();
    private volatile bool _replaced;
    public string? Tab { get; } = tab;
    /// <summary>Ends the stream: another tab took over (Supersede) or this tab opened a newer one (Replace).</summary>
    public CancellationToken Superseded => _superseded.Token;
    /// <summary>Another tab took over: the stream says "superseded". Not when the same tab merely reconnected.</summary>
    public bool WasSuperseded => _superseded.IsCancellationRequested && !_replaced;
    internal void Supersede()
    {
        try { _superseded.Cancel(); } catch (ObjectDisposedException) { }
    }
    internal void Replace()
    {
        _replaced = true;
        Supersede();
    }
    public void Dispose() => _superseded.Dispose();
}
