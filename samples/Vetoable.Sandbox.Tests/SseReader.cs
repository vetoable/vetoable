using System.Text;

namespace Vetoable.Sandbox.Tests;

public sealed record SseFrame(long? Id, string? Event, string Data, bool Comment);

/// <summary>Reads a server-sent event stream frame by frame (comments too, so pings can be seen).</summary>
public sealed class SseReader : IAsyncDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly StreamReader _reader;

    private SseReader(HttpResponseMessage response, Stream body) { _response = response; _reader = new StreamReader(body, Encoding.UTF8); }

    public HttpResponseMessage Response => _response;

    public static async Task<SseReader> OpenAsync(HttpClient http, long? lastEventId = null, string? tab = null, string? query = null)
    {
        var q = string.Join('&', new[] { tab is null ? null : $"tab={tab}", query }.OfType<string>());
        var req = new HttpRequestMessage(HttpMethod.Get, q.Length == 0 ? "/sandbox/stream" : $"/sandbox/stream?{q}");
        if (lastEventId is { } id) req.Headers.Add("Last-Event-ID", id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        return new SseReader(res, await res.Content.ReadAsStreamAsync());
    }

    /// <summary>The next frame, or null when the stream ended.</summary>
    public async Task<SseFrame?> NextAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        long? id = null;
        string? type = null;
        var data = new StringBuilder();
        var comment = false;
        var any = false;
        while (await _reader.ReadLineAsync(cts.Token) is { } line)
        {
            if (line.Length == 0)
            {
                if (!any) continue;
                return new SseFrame(id, type, data.ToString(), comment);
            }
            any = true;
            if (line.StartsWith(':')) { comment = true; data.Append(line[1..].Trim()); }
            else if (line.StartsWith("id: ")) id = long.Parse(line[4..]);
            else if (line.StartsWith("event: ")) type = line[7..];
            else if (line.StartsWith("data: ")) data.Append(line[6..]);
            else if (line.StartsWith("retry: ")) { any = false; }
        }
        return null;
    }

    /// <summary>Frames (pings skipped) until one matches.</summary>
    public async Task<List<SseFrame>> UntilAsync(Func<SseFrame, bool> stop)
    {
        var frames = new List<SseFrame>();
        var deadline = DateTime.UtcNow.AddSeconds(15); // pings keep a stream busy: one deadline for the whole wait
        while (DateTime.UtcNow < deadline && await NextAsync(deadline - DateTime.UtcNow) is { } f)
        {
            if (f.Comment) continue;
            frames.Add(f);
            if (stop(f)) return frames;
        }
        throw new InvalidOperationException("the stream ended or went quiet first: " + string.Join(" | ", frames.Select(f => $"{f.Id} {f.Event}")));
    }

    public async ValueTask DisposeAsync()
    {
        _reader.Dispose();
        _response.Dispose();
        await Task.CompletedTask;
    }
}
