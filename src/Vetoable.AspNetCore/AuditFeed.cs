using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Vetoable.AspNetCore;

/// <summary>
/// An entry the reader passed in order, with the subject who asked for its change (null: the change is gone). That is all the
/// window keeps (a few hundred bytes an entry): the rest of the rights check reads the change itself (<see cref="AuditFeed.TryLatest"/>).
/// </summary>
/// <summary>The host's Partition gave one key to two stores that read different logs.</summary>
internal sealed class PartitionMismatchException(bool perInstance) : Exception("Partition returned one key for two different stores." + (perInstance
    ? " This store's SourceId is per instance. A store made per request must implement IChangeSetStore.SourceId (the same value for the same audit log) to share a Partition key."
    : ""));

internal sealed record FeedEntry(AuditPosition Entry, Principal? Author);

/// <summary>What a stream reads from the reader: entries after its cursor, or "read your backlog up to WindowStart".</summary>
internal sealed record FeedSlice(IReadOnlyList<FeedEntry> Items, bool Behind, long WindowStart, Task Changed);

/// <summary>Where a new stream starts: the reader's position and the entries it already holds above a hole.</summary>
internal sealed record FeedStart(long Cursor, HashSet<long> Known);

/// <summary>
/// The one reader of the audit log of one store (review E3-1, ADR 0017 §8). It reads after the last entry it passed, once per interval
/// whatever the number of streams, and passes consecutive Seqs only: on a hole it waits up to GapWait from the moment it
/// first saw it, then takes it for a rollback (ADR 0017 §2). The changes of each batch are read once for all streams. It keeps
/// the last <see cref="VetoableEventStreamOptions.Retain"/> entries passed, each with its author only, and the changes of the
/// last pass whole; it stops when the last stream closes.
/// </summary>
internal sealed class AuditFeed(IServiceProvider services, VetoableEventStreamOptions o)
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _starting = new(1, 1);
    private readonly List<FeedEntry> _window = []; // Seq in (_windowStart, _passed], in order
    private Dictionary<Guid, ChangeSet?> _latest = []; // the changes of the last pass only, whole, for every stream
    private long _windowStart, _passed;
    private HashSet<long> _ahead = []; // read above a hole, not passed yet
    private DateTimeOffset? _holeSince;
    private int _streams;
    private bool _running;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private string? _source; // the one log this reader serves, for its whole life (ADR 0017 §8)
    private readonly List<IChangeSetStore> _stores = []; // the stores of the open streams: their requests are alive

    /// <summary>The store of an open stream of this key (they are one store, or one partition the host named).</summary>
    private IChangeSetStore Store
    {
        get { lock (_gate) return _stores.Count > 0 ? _stores[^1] : throw new OperationCanceledException("No stream is open."); }
    }
    private DateTimeOffset Now => o.Time.GetUtcNow();

    /// <summary>A stream joins; the reader starts if it was idle. Returns where a stream that starts "now" begins.</summary>
    /// <summary>
    /// Fail closed (ADR 0017 §8): this reader serves the log of the first store it was given, for its whole life; a store of
    /// another log under the same key - a host's Partition gone wrong - is refused before its stream takes any place.
    /// </summary>
    public void Claim(IChangeSetStore store)
    {
        var source = store.SourceId;
        lock (_gate)
        {
            if (_source is { } serving && serving != source)
                throw new PartitionMismatchException(StoreSource.IsPerInstance(source) || StoreSource.IsPerInstance(serving));
            _source = source;
        }
    }

    public async Task<FeedStart> JoinAsync(IChangeSetStore store, CancellationToken ct)
    {
        await _starting.WaitAsync(ct);
        var start = false;
        try
        {
            lock (_gate)
            {
                _streams++;
                _stores.Add(store);
                start = !_running;
                _running = true;
            }
            if (start)
            {
                await BeginAsync(ct);
                var stopping = services.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
                _ = Task.Run(() => RunAsync(stopping), CancellationToken.None);
            }
        }
        catch
        {
            lock (_gate)
            {
                _streams--;
                _stores.Remove(store);
                if (start) _running = false;
            }
            throw;
        }
        finally { _starting.Release(); }
        lock (_gate) return new FeedStart(_passed, [.. _ahead]);
    }

    public void Leave(IChangeSetStore store)
    {
        lock (_gate)
        {
            _streams--;
            _stores.Remove(store);
        }
    }

    /// <summary>
    /// At the head, unless a recent hole lies below it (its next entry written less than GapWait ago): then just below the
    /// hole, so the transaction in flight is still passed on, with the entries above it marked as already there.
    /// </summary>
    private async Task BeginAsync(CancellationToken ct)
    {
        var head = await Store.GetAuditHeadAsync(ct);
        var from = Math.Max(0, head - o.StartScan);
        var tail = await Store.GetAuditAfterAsync(from, o.StartScan, ct);
        long position = head;
        HashSet<long> ahead = [];
        DateTimeOffset? hole = null;
        var previous = from;
        foreach (var e in tail)
        {
            if (e.Seq > previous + 1 && Now - e.AtUtc < o.GapWait)
            {
                position = previous;
                ahead = tail.Where(t => t.Seq > previous).Select(t => t.Seq).ToHashSet();
                hole = Now;
                break;
            }
            previous = e.Seq;
        }
        lock (_gate)
        {
            _window.Clear();
            _windowStart = _passed = position;
            _ahead = ahead;
            _holeSince = hole;
        }
    }

    private async Task RunAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (_streams == 0) { Stop(); return; }
            }
            var full = false;
            try { full = await ReadOnceAsync(stopping); }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { break; }
            catch (Exception) { } // the database is away: the streams stay open, the next interval tries again
            if (full) continue;
            try { await Task.Delay(o.Poll, o.Time, stopping); }
            catch (OperationCanceledException) { break; }
        }
        lock (_gate) Stop();
    }

    /// <summary>No stream: stop polling and hold no window (ADR 0017 §8). The next stream starts the reader again.</summary>
    private void Stop()
    {
        _running = false;
        _window.Clear();
        _latest = [];
        _ahead = [];
    }

    /// <summary>One read of the log for every stream. True when a full batch passed (more is waiting).</summary>
    private async Task<bool> ReadOnceAsync(CancellationToken ct)
    {
        long cursor;
        lock (_gate) cursor = _passed;
        var batch = await Store.GetAuditAfterAsync(cursor, o.BatchSize, ct);
        var passing = new List<AuditPosition>();
        var atHole = false;
        foreach (var e in batch)
        {
            if (e.Seq > cursor + 1)
            {
                // A number is missing: a transaction in flight, or one rolled back. Wait for it, then go on (ADR 0017 §2).
                _holeSince ??= Now;
                if (Now - _holeSince < o.GapWait) { atHole = true; break; }
            }
            _holeSince = null;
            passing.Add(e);
            cursor = e.Seq;
        }
        // Each change once per batch, for all streams; rights are the streams' business, at sending.
        var changes = new Dictionary<Guid, ChangeSet?>();
        foreach (var id in passing.Select(e => e.ChangeSetId).Distinct()) changes[id] = await Store.GetAsync(id, ct);
        TaskCompletionSource? changed = null;
        lock (_gate)
        {
            _ahead = batch.Skip(passing.Count).Select(e => e.Seq).ToHashSet();
            if (passing.Count > 0)
            {
                _window.AddRange(passing.Select(e => new FeedEntry(e, changes[e.ChangeSetId]?.Author.Subject)));
                _latest = changes;
                _passed = cursor;
                if (_window.Count > o.Retain)
                {
                    var drop = _window.Count - o.Retain;
                    _windowStart = _window[drop - 1].Entry.Seq;
                    _window.RemoveRange(0, drop);
                }
                changed = _changed;
                _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        changed?.TrySetResult();
        return batch.Count == o.BatchSize && !atHole;
    }

    /// <summary>The change as the last pass read it, if it was in that pass (null inside: it is gone).</summary>
    public bool TryLatest(Guid id, out ChangeSet? change)
    {
        lock (_gate) return _latest.TryGetValue(id, out change);
    }

    /// <summary>At most <paramref name="max"/> passed entries after <paramref name="cursor"/>, and a task that completes on the next pass.</summary>
    public FeedSlice Read(long cursor, int max)
    {
        lock (_gate)
        {
            if (cursor < _windowStart) return new FeedSlice([], true, _windowStart, _changed.Task);
            var from = _window.FindIndex(p => p.Entry.Seq > cursor);
            var items = from < 0 ? [] : _window.GetRange(from, Math.Min(max, _window.Count - from));
            return new FeedSlice(items, false, _windowStart, _changed.Task);
        }
    }
}

