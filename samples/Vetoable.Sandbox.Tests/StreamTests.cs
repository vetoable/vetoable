using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Tests;

/// <summary>Design task 4: one stream per tab with ids, Last-Event-ID resume without duplicates or gaps, resync, ping.</summary>
public sealed class StreamTests : IAsyncLifetime
{
    private SandboxHost _host = null!;
    public Task InitializeAsync() { _host = new SandboxHost(settings: ("Sandbox:KeepAlive", "00:00:00.300")); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static Task<HttpResponseMessage> Approve(HttpClient http, string who, Guid id) =>
        http.SendAsync(SandboxHost.As(who, HttpMethod.Post, $"/vetoable/changesets/{id}/approve", new { }));

    private static string? CloudType(SseFrame f) => f.Event == "changeset" ? JsonDocument.Parse(f.Data).RootElement.GetProperty("event").GetString() : null;

    [Fact]
    public async Task The_whole_tour_arrives_on_one_stream_in_order()
    {
        var visitor = await _host.SessionAsync();
        await using var sse = await SseReader.OpenAsync(visitor);
        Assert.Equal("text/event-stream", sse.Response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no", sse.Response.Headers.GetValues("X-Accel-Buffering").Single());

        var id = await SandboxHost.ProposedRefundAsync(visitor);
        await Approve(visitor, "nora", id);
        var frames = new List<SseFrame>();
        frames.AddRange(await sse.UntilAsync(f =>
        {
            frames.Add(f);
            return frames.Any(x => x.Event == "order") && frames.Any(x => x.Event == "feed" && x.Data.Contains("\"kind\":\"email\""));
        }));
        frames = frames.DistinctBy(f => f.Id).ToList();

        var ids = frames.Select(f => f.Id!.Value).ToList();
        Assert.Equal(Enumerable.Range((int)ids[0], ids.Count).Select(i => (long)i), ids); // contiguous: nothing missed, nothing twice
        Assert.Contains(frames, f => f.Event == "feed" && f.Data.Contains("\"kind\":\"complaint\""));
        Assert.Contains(frames, f => f.Event == "feed" && f.Data.Contains("\"step\":\"proposed\""));
        Assert.Contains(frames, f => f.Event == "history");
        var types = frames.Select(CloudType).OfType<string>().ToList();
        Assert.Equal("vetoable.changeset.proposed", types[0]);
        Assert.Equal("vetoable.changeset.applied", types[^1]);
        var card = JsonDocument.Parse(frames.Last(f => f.Event == "changeset").Data).RootElement;
        Assert.Equal(("applied", id), (card.GetProperty("status").GetString(), card.GetProperty("id").GetGuid()));
        var order = JsonDocument.Parse(frames.Last(f => f.Event == "order").Data).RootElement;
        Assert.Equal((10249, 49.90m), (order.GetProperty("id").GetInt32(), order.GetProperty("refunded").GetDecimal()));
    }

    [Fact]
    public async Task A_reconnect_with_Last_Event_ID_gets_exactly_what_it_missed()
    {
        var visitor = await _host.SessionAsync();
        var state = await SandboxHost.StateAsync(visitor);
        var from = state.GetProperty("lastEventId").GetInt64();
        long lastSeen;
        Guid id;
        await using (var first = await SseReader.OpenAsync(visitor, from))
        {
            id = await SandboxHost.ProposedRefundAsync(visitor);
            lastSeen = (await first.UntilAsync(f => f.Data.Contains("\"step\":\"proposed\""))).Last().Id!.Value;
        } // the tab sleeps

        await Approve(visitor, "nora", id);
        await SandboxHost.UntilAsync(visitor, s => SandboxHost.Emails(s).Any(), "the email");

        await using var resumed = await SseReader.OpenAsync(visitor, lastSeen);
        var missed = await resumed.UntilAsync(f => f.Event == "feed" && f.Data.Contains("\"kind\":\"email\""));
        Assert.Equal(lastSeen + 1, missed[0].Id);
        Assert.Equal(missed.Select(f => f.Id).Distinct().Count(), missed.Count);
        Assert.Equal(Enumerable.Range((int)lastSeen + 1, missed.Count).Select(i => (long?)i), missed.Select(f => f.Id));
    }

    [Fact]
    public async Task An_id_from_elsewhere_gets_resync_with_the_newest_id()
    {
        var visitor = await _host.SessionAsync();
        await using var sse = await SseReader.OpenAsync(visitor, 999_999);
        var first = await sse.NextAsync();
        Assert.Equal("resync", first!.Event);
        var last = JsonDocument.Parse(first.Data).RootElement.GetProperty("lastEventId").GetInt64();
        Assert.Equal(last, first.Id);
    }

    /// <summary>
    /// CI 15.12: a tab's stream dropped after Reset before its first event; the browser reconnected to the same URL without
    /// Last-Event-ID, and "no cursor" meant "from now": the trick's messages never reached its chat. The SPA now always puts
    /// the snapshot's cursor in the URL, 0 included; 0 replays the cell's events from its first. A contract guard: the server
    /// already did this; the SPA now depends on it.
    /// </summary>
    [Fact]
    public async Task A_cursor_of_0_in_the_query_replays_from_the_cells_first_event()
    {
        var visitor = await _host.SessionAsync();
        var cell = (await SandboxHost.StateAsync(visitor)).GetProperty("cellId").GetString()!;
        (await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 10249, amount = 49.90m, text = "The vase arrived broken." })).EnsureSuccessStatusCode();
        await SandboxHost.UntilAsync(visitor, s => s.GetProperty("lastEventId").GetInt64() >= 1, "an event");

        await using var sse = await SseReader.OpenAsync(visitor, tab: "t", query: $"cell={cell}&lastEventId=0");
        var frames = await sse.UntilAsync(f => f.Event == "feed" && f.Data.Contains("\"complaint\""));
        Assert.Equal(1, frames[0].Id);
        Assert.DoesNotContain(frames, f => f.Event == "resync");
    }

    /// <summary>
    /// Every cell counts its ids from 1, so after another tab's Reset an old stream reconnecting with the new cookie and the
    /// old cell's Last-Event-ID looked like a valid cursor here and skipped the new cell's first events. ?cell= binds the
    /// cursor to its cell: another cell's cursor gets a resync with the newest id.
    /// </summary>
    [Fact]
    public async Task A_cursor_from_the_cell_before_a_reset_gets_resync_not_a_resume()
    {
        var visitor = await _host.SessionAsync();
        var old = (await SandboxHost.StateAsync(visitor)).GetProperty("cellId").GetString()!;
        (await visitor.PostAsync("/sandbox/reset", null)).EnsureSuccessStatusCode();
        (await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 10249, amount = 49.90m, text = "The vase arrived broken." })).EnsureSuccessStatusCode();
        // The complaint's agent keeps publishing into the new cell while this test runs, so its newest id is a moving target:
        // the promise is the resync and that nothing of the new cell is skipped, not an absolute count.
        var now = await SandboxHost.UntilAsync(visitor, s => s.GetProperty("lastEventId").GetInt64() >= 2, "events in the new cell");
        var seen = now.GetProperty("lastEventId").GetInt64();
        Assert.NotEqual(old, now.GetProperty("cellId").GetString());

        await using var stale = await SseReader.OpenAsync(visitor, lastEventId: 1, tab: "old", query: $"cell={old}");
        var first = await stale.NextAsync();
        Assert.Equal("resync", first!.Event);
        var newest = JsonDocument.Parse(first.Data).RootElement.GetProperty("lastEventId").GetInt64();
        Assert.True(newest >= seen, $"the resync names the newest id ({newest}), which is not behind what the state showed ({seen})");

        // The same cursor with this cell's name is a plain resume: every event of the new cell after 1, in order, none skipped.
        await using var here = await SseReader.OpenAsync(visitor, lastEventId: 1, tab: "new", query: $"cell={now.GetProperty("cellId").GetString()}");
        var frames = await here.UntilAsync(f => f.Id >= newest);
        Assert.Equal(Enumerable.Range(2, (int)newest - 1).Select(i => (long?)i), frames.Select(f => f.Id));
    }

    [Fact]
    public async Task A_quiet_stream_is_kept_alive_with_a_ping()
    {
        var visitor = await _host.SessionAsync();
        await using var sse = await SseReader.OpenAsync(visitor);
        var frame = await sse.NextAsync(TimeSpan.FromSeconds(5));
        Assert.True(frame!.Comment);
        Assert.Equal("ping", frame.Data);
    }

    [Fact]
    public async Task Reset_tells_the_old_stream_and_ends_it()
    {
        var visitor = await _host.SessionAsync();
        await using var sse = await SseReader.OpenAsync(visitor);
        await visitor.PostAsync("/sandbox/reset", null);
        var frames = await sse.UntilAsync(f => f.Event == "cell");
        Assert.Contains("\"reset\"", frames.Last().Data);
        Assert.Null(await sse.NextAsync());
    }

    /// <summary>
    /// CI flake (multi-tab E2E under CPU throttling): one tab re-opening its stream several times after a Replay counted as
    /// several tabs, so the other tab's live stream was superseded and paused. A tab's new stream replaces its own old one.
    /// </summary>
    [Fact]
    public async Task One_tab_reopening_its_stream_takes_one_slot_and_never_pauses_another_tab()
    {
        var visitor = await _host.SessionAsync();
        await using var other = await SseReader.OpenAsync(visitor, tab: "tab-a");
        var mine = new List<SseReader>();
        for (var i = 0; i < 4; i++) mine.Add(await SseReader.OpenAsync(visitor, tab: "tab-b")); // B reconnects 4 times
        Assert.Null(await mine[0].NextAsync(TimeSpan.FromSeconds(5)) is { Event: "cell" } f && f.Data.Contains("superseded") ? f : null);
        // Tab A still gets live events: nothing paused it.
        (await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 10249, amount = 49.90m, text = "The vase arrived broken." })).EnsureSuccessStatusCode();
        Assert.Contains(await other.UntilAsync(f => f.Event == "feed"), f => f.Data.Contains("\"complaint\""));
        Assert.DoesNotContain(await mine[3].UntilAsync(f => f.Event == "feed"), f => f.Data.Contains("superseded"));
        foreach (var s in mine) await s.DisposeAsync();
    }

    [Fact]
    public async Task A_fourth_tab_takes_over_and_the_oldest_stream_hears_superseded()
    {
        var visitor = await _host.SessionAsync();
        var open = new List<SseReader>();
        for (var i = 0; i < 3; i++) open.Add(await SseReader.OpenAsync(visitor));
        await using var fourth = await SseReader.OpenAsync(visitor);
        Assert.Equal(HttpStatusCode.OK, fourth.Response.StatusCode); // the newest tab always works
        var oldest = await open[0].UntilAsync(f => f.Event == "cell");
        Assert.Equal("{\"reason\":\"superseded\"}", oldest.Last().Data);
        Assert.Null(oldest.Last().Id); // not an event of the cell: no id, nothing to resume
        Assert.Null(await open[0].NextAsync()); // and it ends
        // The others are untouched: a change still reaches the newest stream.
        (await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 10249, amount = 49.90m, text = "The vase arrived broken." })).EnsureSuccessStatusCode();
        Assert.Contains(await fourth.UntilAsync(f => f.Event == "feed"), f => f.Data.Contains("\"complaint\""));
        foreach (var s in open) await s.DisposeAsync();
    }
}

/// <summary>The event log itself: replay boundaries and a reader that stopped reading.</summary>
public sealed class CellEventsTests
{
    [Fact]
    public void Missed_events_are_replayed_once_and_old_ones_need_a_resync()
    {
        var events = new CellEvents(keep: 5);
        for (var i = 0; i < 10; i++) events.Publish("feed", new { i });
        using var recent = events.Subscribe(7);
        Assert.False(recent.Resync);
        Assert.Equal([8L, 9L, 10L], recent.Missed.Select(e => e.Id));
        using var old = events.Subscribe(2); // 3..5 are no longer kept
        Assert.True(old.Resync);
        Assert.Empty(old.Missed);
        using var exact = events.Subscribe(5); // 6..10 are all kept
        Assert.False(exact.Resync);
        Assert.Equal(5, exact.Missed.Count);
    }

    [Fact]
    public void A_cursor_from_another_cell_needs_a_resync_even_when_its_number_exists_here()
    {
        var events = new CellEvents();
        for (var i = 0; i < 3; i++) events.Publish("feed", new { i });
        using var foreign = events.Subscribe(1, fromThisCell: false);
        Assert.True(foreign.Resync);
        Assert.Empty(foreign.Missed);
        Assert.Equal(3, foreign.LastId);
        using var own = events.Subscribe(1);
        Assert.Equal([2L, 3L], own.Missed.Select(e => e.Id));
        using var zero = events.Subscribe(0); // a page that has seen no event yet: everything kept
        Assert.False(zero.Resync);
        Assert.Equal([1L, 2L, 3L], zero.Missed.Select(e => e.Id));
    }

    [Fact]
    public void A_reader_that_stopped_reading_is_dropped_and_marked()
    {
        var events = new CellEvents();
        using var slow = events.Subscribe(null);
        for (var i = 0; i < 300; i++) events.Publish("feed", new { i });
        Assert.True(slow.Overflowed);
        Assert.True(slow.Live.Completion.IsCompleted || slow.Live.Count == 256);
    }
}
