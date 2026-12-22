using System.Text.Json;
using System.Threading.Channels;

namespace Vetoable.Sandbox.Cells;

/// <summary>One event of a cell's stream: id is a number that only grows inside the cell.</summary>
public sealed record CellEvent(long Id, string Type, string DataJson);

/// <summary>
/// The cell's one event log for its streams (design §5 "Live updates"): feed, changeset, order and cell events. Everything that
/// happens in the cell is published here once; every open stream gets it through its own channel. The last events are kept so
/// a reconnect with Last-Event-ID gets exactly what it missed; a reader too far behind is told to resync instead.
/// </summary>
public sealed class CellEvents(int keep = 500)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private readonly object _lock = new();
    private readonly LinkedList<CellEvent> _recent = new();
    private readonly List<Subscriber> _subscribers = new();
    private long _last;
    private bool _closed;

    public long LastId { get { lock (_lock) return _last; } }

    public CellEvent Publish(string type, object data) => PublishJson(type, JsonSerializer.Serialize(data, Web));

    public CellEvent PublishJson(string type, string dataJson)
    {
        lock (_lock)
        {
            var e = new CellEvent(++_last, type, dataJson);
            if (_closed) return e;
            _recent.AddLast(e);
            if (_recent.Count > keep) _recent.RemoveFirst();
            foreach (var s in _subscribers.ToList())
                if (!s.Channel.Writer.TryWrite(e)) // a reader that stopped reading: it resyncs instead of holding memory
                {
                    s.Overflowed = true;
                    s.Channel.Writer.TryComplete();
                    _subscribers.Remove(s);
                }
            return e;
        }
    }

    /// <summary>
    /// Starts listening after <paramref name="after"/> (null: from now). Atomic with Publish: the missed events and the live ones
    /// neither overlap nor leave a gap. Resync when the missed events are no longer kept, or the id is not from this cell:
    /// beyond this cell's newest, or <paramref name="fromThisCell"/> false - every cell counts from 1, so another cell's cursor
    /// (an old stream reconnecting with the new cookie after another tab's Reset) would look valid here and skip this cell's
    /// first events.
    /// </summary>
    public Subscription Subscribe(long? after, bool fromThisCell = true)
    {
        lock (_lock)
        {
            var oldest = _recent.First?.Value.Id ?? _last + 1;
            var resync = after is { } a && (!fromThisCell || a > _last || a < oldest - 1);
            var missed = after is { } from && !resync ? _recent.Where(e => e.Id > from).ToList() : [];
            var s = new Subscriber(Channel.CreateBounded<CellEvent>(new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.Wait }));
            if (_closed) s.Channel.Writer.TryComplete();
            else _subscribers.Add(s);
            return new Subscription(this, s, missed, resync, _last);
        }
    }

    /// <summary>The cell ends (reset, expired, evicted): a last "cell" event, then every stream completes.</summary>
    public void Close(string reason)
    {
        Publish("cell", new { reason });
        lock (_lock)
        {
            _closed = true;
            foreach (var s in _subscribers) s.Channel.Writer.TryComplete();
            _subscribers.Clear();
        }
    }

    public bool Closed { get { lock (_lock) return _closed; } }

    private void Remove(Subscriber s) { lock (_lock) _subscribers.Remove(s); }

    public sealed class Subscriber(Channel<CellEvent> channel)
    {
        public Channel<CellEvent> Channel { get; } = channel;
        public volatile bool Overflowed;
    }

    public sealed class Subscription(CellEvents owner, Subscriber subscriber, IReadOnlyList<CellEvent> missed, bool resync, long lastId) : IDisposable
    {
        public IReadOnlyList<CellEvent> Missed { get; } = missed;
        public bool Resync { get; } = resync;
        /// <summary>The newest id when subscribing: after a resync, the client continues from here.</summary>
        public long LastId { get; } = lastId;
        public ChannelReader<CellEvent> Live => subscriber.Channel.Reader;
        public bool Overflowed => subscriber.Overflowed;
        public void Dispose() => owner.Remove(subscriber);
    }
}
