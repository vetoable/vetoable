using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore;

internal sealed class EventStreamSession(HttpContext http, Principal me, VetoableEventStreamOptions o, StreamRegistry streams, AuditFeed feed,
    IChangeSetStore store)
{
    private readonly IChangeSetStore _store = store;
    private readonly ChangeSetService _service = http.RequestServices.GetRequiredService<ChangeSetService>();
    private readonly IVetoableAuthorizer _auth = http.RequestServices.GetRequiredService<IVetoableAuthorizer>();
    private readonly CancellationToken _ct = http.RequestAborted;
    private long _cursor, _written = -1;
    private HashSet<long> _known = [];
    private DateTimeOffset Now => o.Time.GetUtcNow();

    public async Task RunAsync(string lastEventId)
    {
        using var evicted = new CancellationTokenSource();
        var slot = streams.Add($"{me.Kind}:{me.Id}", evicted);
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(_ct, evicted.Token);
        var joined = false;
        try
        {
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            var now = await feed.JoinAsync(_store, _ct);
            joined = true;
            var resync = await StartAsync(lastEventId, now);
            await WriteAsync($"id: {_cursor}\nevent: ready\ndata: {{}}\n\n");
            if (resync is not null) await WriteAsync($"id: {_cursor}\nevent: resync\ndata: {VetoableEventStream.Json(new StreamResync(resync))}\n\n");
            _written = _cursor;
            await http.Response.Body.FlushAsync(_ct);

            var until = Now + o.MaxDuration;
            var ping = Now + o.KeepAlive;
            while (true)
            {
                if (evicted.IsCancellationRequested)
                {
                    // U4: a new stream of this person never waits; the oldest steps aside and its client polls.
                    await WriteAsync("event: evicted\ndata: {}\n\n");
                    await http.Response.Body.FlushAsync(_ct);
                    return;
                }
                if (Now >= until) return;

                var slice = feed.Read(_cursor, o.BatchSize);
                var more = slice.Behind ? await CatchUpAsync(slice.WindowStart) : await SendAsync(slice.Items);
                if (_written != _cursor)
                {
                    // Past entries this person may not see: only the cursor moves, no event (EventSource keeps the id).
                    await WriteAsync($"id: {_cursor}\n\n");
                    _written = _cursor;
                }
                if (Now >= ping)
                {
                    await WriteAsync(": ping\n\n");
                    ping = Now + o.KeepAlive;
                }
                await http.Response.Body.FlushAsync(_ct);
                if (more) continue;
                var wait = new[] { ping - Now, until - Now }.Min();
                if (wait <= TimeSpan.Zero) continue;
                try { await slice.Changed.WaitAsync(wait, o.Time, wake.Token); }
                catch (TimeoutException) { }
                catch (OperationCanceledException) when (evicted.IsCancellationRequested && !_ct.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested) { } // the client left
        finally
        {
            if (joined) feed.Leave(_store);
            streams.Remove(slot);
        }
    }

    /// <summary>The reader's entries, with this person's rights checked as each is sent. True when there may be more.</summary>
    private async Task<bool> SendAsync(IReadOnlyList<FeedEntry> items)
    {
        var seen = new Dictionary<Guid, bool>(); // rights per change, for this batch: checked as it is sent
        foreach (var p in items)
        {
            _cursor = p.Entry.Seq;
            if (_known.Remove(p.Entry.Seq)) continue; // already there when this stream started
            if (!seen.TryGetValue(p.Entry.ChangeSetId, out var visible))
                seen[p.Entry.ChangeSetId] = visible = await VisibleAsync(p);
            if (!visible) continue;
            await WriteEventAsync(p.Entry);
        }
        return items.Count == o.BatchSize;
    }

    /// <summary>
    /// PeopleView's rule: the author's subject, or someone who may approve it. The author needs no read; anyone else is checked
    /// on the change the reader's last pass read (once for every stream), or on the change read now for an older entry.
    /// </summary>
    private async Task<bool> VisibleAsync(FeedEntry p)
    {
        if (p.Author is not { } author) return false; // the change is gone
        if (author.Id == me.Id && author.Kind == me.Kind) return true;
        var cs = feed.TryLatest(p.Entry.ChangeSetId, out var latest) ? latest : await _store.GetAsync(p.Entry.ChangeSetId, _ct);
        return cs is not null && await PeopleView.MaySeeAsync(_auth, me, cs, _ct, _service);
    }

    /// <summary>
    /// Behind what the reader keeps (a resume): this stream reads its own backlog up to where the reader's entries begin. The
    /// reader has waited for the holes there already, so the backlog is read as it is.
    /// </summary>
    private async Task<bool> CatchUpAsync(long windowStart)
    {
        var batch = (await _store.GetAuditAfterAsync(_cursor, o.BatchSize, _ct)).Where(e => e.Seq <= windowStart).ToList();
        var seen = new Dictionary<Guid, bool>();
        foreach (var e in batch)
        {
            _cursor = e.Seq;
            if (!seen.TryGetValue(e.ChangeSetId, out var visible))
                seen[e.ChangeSetId] = visible = await _store.GetAsync(e.ChangeSetId, _ct) is { } cs
                                                && await PeopleView.MaySeeAsync(_auth, me, cs, _ct, _service);
            if (visible) await WriteEventAsync(e);
        }
        // The reader's window starts at an entry it read, so the backlog reaches it; should it not, do not spin.
        if (batch.Count == 0) _cursor = windowStart;
        return true;
    }

    private async Task WriteEventAsync(AuditPosition e)
    {
        // A question (ADR 0023): which change and where, never its text - the reader asks for the thread with its own rights.
        if (PackageAudit.IsPackageEvent(e.Event)) { _written = e.Seq; return; } // a package's entry (ADR 0026 §5.8): no change set event
        if (QuestionAudit.IsQuestion(e.Event))
            await WriteAsync($"id: {e.Seq}\nevent: question\ndata: {VetoableEventStream.Json(new StreamQuestionEvent(e.ChangeSetId, e.Seq))}\n\n");
        else
            await WriteAsync($"id: {e.Seq}\nevent: changeset\ndata: {VetoableEventStream.Json(new StreamChangeSetEvent(ChangeSetEvent.TypeFor(e.Event), e.ChangeSetId, e.Version))}\n\n");
        _written = e.Seq;
    }

    /// <summary>Where the stream starts; a resync reason when the cursor cannot be resumed.</summary>
    private async Task<string?> StartAsync(string lastEventId, FeedStart now)
    {
        if (lastEventId.Length == 0) { From(now); return null; }
        var head = await _store.GetAuditHeadAsync(_ct);
        if (!long.TryParse(lastEventId, NumberStyles.None, CultureInfo.InvariantCulture, out var after) || after > head)
        {
            From(now);
            return VetoableEventStream.UnknownCursor; // not a Seq of this database
        }
        if (head - after > o.ResyncAfter)
        {
            From(now);
            return VetoableEventStream.TooFarBehind;
        }
        _cursor = after;
        return null;
    }

    private void From(FeedStart now)
    {
        _cursor = now.Cursor;
        _known = now.Known;
    }

    private Task WriteAsync(string text) => http.Response.WriteAsync(text, _ct);
}

