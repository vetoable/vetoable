namespace Vetoable.AspNetCore;

/// <summary>
/// The readers of one <c>MapVetoableEvents</c>, one per store key (ADR 0017 §8): made by the first stream of a key, shared by
/// its streams with their per-person limit, and removed <see cref="VetoableEventStreamOptions.FeedIdle"/> after the last one
/// closes. A key never reads another key's log.
/// </summary>
internal sealed class AuditFeeds(IServiceProvider services, VetoableEventStreamOptions o)
{
    internal sealed class Reader(AuditFeed feed, StreamRegistry streams)
    {
        public AuditFeed Feed => feed;
        public StreamRegistry Streams => streams;
        public int Open;
        public long Generation;
    }

    private readonly Dictionary<object, Reader> _byKey = new();

    /// <summary>Keys with a reader now (tests, diagnostics).</summary>
    public int Count
    {
        get { lock (_byKey) return _byKey.Count; }
    }

    public Reader Enter(object key)
    {
        lock (_byKey)
        {
            if (!_byKey.TryGetValue(key, out var reader))
                _byKey[key] = reader = new Reader(new AuditFeed(services, o), new StreamRegistry(o.MaxStreamsPerPerson));
            reader.Open++;
            reader.Generation++;
            return reader;
        }
    }

    public void Exit(object key, Reader reader)
    {
        long generation;
        lock (_byKey)
        {
            if (--reader.Open > 0) return;
            generation = reader.Generation;
        }
        // Kept a while without streams (a reload, EventSource's retry), then gone - unless a stream came back meanwhile.
        _ = Task.Delay(o.FeedIdle, o.Time).ContinueWith(_ =>
        {
            lock (_byKey)
                if (reader.Generation == generation && _byKey.TryGetValue(key, out var now) && ReferenceEquals(now, reader))
                    _byKey.Remove(key);
        }, TaskScheduler.Default);
    }
}
