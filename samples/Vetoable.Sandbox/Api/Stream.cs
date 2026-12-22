using System.Globalization;
using System.Text;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Api;

/// <summary>
/// GET /sandbox/stream: one server-sent event stream per tab for everything in the cell (not one per change: HTTP/1.1 allows
/// six connections). Events: feed, changeset (the store's CloudEvent), order, cell (reset, expired, evicted), resync.
/// <list type="bullet">
/// <item>id is a number that only grows in the cell; a reconnect with Last-Event-ID (or ?lastEventId=) gets exactly what it missed.</item>
/// <item>Too far behind, or an id from another cell (?cell= names the cell the cursor is from): "resync" (its id is the newest),
/// and the SPA re-reads /sandbox/state.</item>
/// <item>": ping" every 15 s keeps proxies and the ACA ingress from closing a quiet stream.</item>
/// <item>One more tab than allowed takes over: the oldest stream gets "cell" {"reason":"superseded"} (no id) and ends.</item>
/// </list>
/// </summary>
public static class Stream
{
    public static async Task RunAsync(HttpContext http, SandboxOptions options)
    {
        var cell = CellBinding.Of(http);
        var tab = http.Request.Query["tab"].ToString();
        var slot = cell.OpenStream(options.Limits.StreamsPerCell, tab.Length is > 0 and <= 64 ? tab : null);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, slot.Superseded);
        var ct = both.Token;
        try
        {
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            await Write(http, "retry: 2000\n\n", ct);
            var after = LastEventId(http);
            // ?cell= names the cell the cursor was read in; the browser repeats the URL on its own reconnects, so the binding
            // holds for the Last-Event-ID it sends too. No ?cell= (an older page): the cursor is taken as this cell's.
            var cursorCell = http.Request.Query["cell"].ToString();
            var fromThisCell = cursorCell.Length == 0 || cursorCell == cell.Id;
            while (true)
            {
                using var sub = cell.Events.Subscribe(after, fromThisCell);
                if (sub.Resync) await Write(http, Frame(sub.LastId, "resync", $"{{\"lastEventId\":{sub.LastId}}}"), ct);
                foreach (var e in sub.Missed) await Write(http, Frame(e), ct);
                await http.Response.Body.FlushAsync(ct);
                await LiveAsync(http, sub, options.KeepAlive, ct);
                if (!sub.Overflowed || cell.Events.Closed) return; // the cell ended (its last event said why)
                after = long.MaxValue; // this reader fell behind: resync, then live again
                fromThisCell = true;
            }
        }
        catch (OperationCanceledException) when (slot.WasSuperseded && !http.RequestAborted.IsCancellationRequested)
        {
            // A newer tab of this cell took over: say so (no id: it is not an event of the cell) and end.
            await Write(http, "event: cell\ndata: {\"reason\":\"superseded\"}\n\n", http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { } // the tab left, or opened a newer stream
        finally { cell.CloseStream(slot); }
    }

    private static async Task LiveAsync(HttpContext http, CellEvents.Subscription sub, TimeSpan keepAlive, CancellationToken ct)
    {
        Task<bool>? waiting = null;
        while (true)
        {
            waiting ??= sub.Live.WaitToReadAsync(ct).AsTask();
            if (await Task.WhenAny(waiting, Task.Delay(keepAlive, ct)) != waiting)
            {
                await Write(http, ": ping\n\n", ct);
                await http.Response.Body.FlushAsync(ct);
                continue;
            }
            if (!await waiting) return; // completed: cell closed or this reader overflowed
            waiting = null;
            while (sub.Live.TryRead(out var e)) await Write(http, Frame(e), ct);
            await http.Response.Body.FlushAsync(ct);
        }
    }

    private static long? LastEventId(HttpContext http)
    {
        var raw = http.Request.Headers["Last-Event-ID"].ToString();
        if (raw.Length == 0) raw = http.Request.Query["lastEventId"].ToString();
        return long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    private static string Frame(CellEvent e) => Frame(e.Id, e.Type, e.DataJson);

    private static string Frame(long id, string type, string data) => $"id: {id}\nevent: {type}\ndata: {data}\n\n";

    private static Task Write(HttpContext http, string text, CancellationToken ct) => http.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(text), ct).AsTask();
}
