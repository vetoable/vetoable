using Microsoft.AspNetCore.Authorization;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>One server-sent message as EventSource reads it.</summary>
public sealed record SseMessage(string? Id, string? Event, string? Data, bool Comment)
{
    public JsonElement Json => JsonDocument.Parse(Data!).RootElement;
}

/// <summary>Reads a stream message by message while it is open; keeps the last id like EventSource.</summary>
public sealed class SseReader : IAsyncDisposable
{
    private readonly HttpClient _http;
    private readonly HttpResponseMessage _response;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<SseMessage> _messages = Channel.CreateUnbounded<SseMessage>();
    private readonly Task _pump;

    public HttpStatusCode Status => _response.StatusCode;
    public string? LastId { get; private set; }
    public long Cursor => long.Parse(LastId!);
    public bool Ended { get; private set; }
    private readonly System.Text.StringBuilder _raw = new();

    /// <summary>Everything the stream sent so far, as text: comments and ids included.</summary>
    public string Raw
    {
        get { lock (_raw) return _raw.ToString(); }
    }

    private SseReader(HttpClient http, HttpResponseMessage response)
    {
        _http = http;
        _response = response;
        _pump = response.IsSuccessStatusCode ? Task.Run(PumpAsync) : Task.CompletedTask;
    }

    public static async Task<SseReader> Open(WebShop shop, string? user, string path = "/vetoable/events", string? lastEventId = null, string? token = null)
    {
        var http = shop.Http(token ?? (user is null ? null : shop.Token(user)));
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (lastEventId is not null) request.Headers.Add("Last-Event-ID", lastEventId);
        using var headers = new CancellationTokenSource(TimeSpan.FromSeconds(10)); // a stream that never starts fails the test, never hangs it
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headers.Token);
        return new SseReader(http, response);
    }

    /// <summary>Opens a stream and waits for its ready message.</summary>
    public static async Task<SseReader> Ready(WebShop shop, string user, string path = "/vetoable/events", string? lastEventId = null)
    {
        var r = await Open(shop, user, path, lastEventId);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal("ready", (await r.NextEvent()).Event);
        return r;
    }

    private async Task PumpAsync()
    {
        try
        {
            using var reader = new StreamReader(await _response.Content.ReadAsStreamAsync(_stop.Token));
            string? id = null, evt = null, data = null;
            var comment = false;
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                lock (_raw) _raw.Append(line).Append('\n');
                if (line.Length == 0)
                {
                    await _messages.Writer.WriteAsync(new SseMessage(id, evt, data, comment && id is null && evt is null && data is null));
                    id = evt = data = null;
                    comment = false;
                }
                else if (line.StartsWith(':')) comment = true;
                else
                {
                    var colon = line.IndexOf(':');
                    var (field, value) = (line[..colon], line[(colon + 1)..].TrimStart(' '));
                    if (field == "id") id = value;
                    else if (field == "event") evt = value;
                    else if (field == "data") data = value;
                }
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested) { }
        finally
        {
            Ended = true;
            _messages.Writer.TryComplete();
        }
    }

    /// <summary>The next message of any kind (comments and id-only blocks included); null when the stream ended.</summary>
    public async Task<SseMessage?> Next(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        try
        {
            var m = await _messages.Reader.ReadAsync(cts.Token);
            if (m.Id is not null) LastId = m.Id; // as the client has read it
            return m;
        }
        catch (ChannelClosedException) { return null; }
    }

    /// <summary>The next named event (ready, changeset, resync, evicted), skipping pings and id-only blocks.</summary>
    public async Task<SseMessage> NextEvent(TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (true)
        {
            var left = until - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new TimeoutException("No event.");
            var m = await Next(left) ?? throw new InvalidOperationException("The stream ended.");
            if (m.Event is not null) return m;
        }
    }

    /// <summary>Every named event until the cursor reaches <paramref name="seq"/>.</summary>
    public async Task<List<SseMessage>> EventsUntil(long seq, TimeSpan? timeout = null)
    {
        var events = new List<SseMessage>();
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (LastId is null || Cursor < seq)
        {
            var left = until - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new TimeoutException($"The cursor is {LastId}, not {seq}.");
            var m = await Next(left) ?? throw new InvalidOperationException("The stream ended.");
            if (m.Event is not null) events.Add(m);
        }
        return events;
    }

    /// <summary>Messages that arrive within <paramref name="window"/>.</summary>
    public async Task<List<SseMessage>> During(TimeSpan window)
    {
        var got = new List<SseMessage>();
        var until = DateTime.UtcNow + window;
        while (DateTime.UtcNow < until)
        {
            try
            {
                if (await Next(until - DateTime.UtcNow) is { } m) got.Add(m);
                else break;
            }
            catch (OperationCanceledException) { break; }
        }
        return got;
    }

    public async Task WaitEnded(TimeSpan? timeout = null)
    {
        await _pump.WaitAsync(timeout ?? TimeSpan.FromSeconds(10));
        Assert.True(Ended);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _response.Dispose();
        try { await _pump.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { }
        _http.Dispose();
    }
}

/// <summary>
/// The store, but audit entries of a held write stay unread until released: a transaction that took its Seq and has not
/// committed yet (ADR 0017 §2). Writes still happen at once; only the stream's reads of the log skip them.
/// </summary>
public sealed class HoldingStore(IChangeSetStore inner) : IChangeSetStore
{
    public sealed class Hold
    {
        public Guid? ChangeSetId { get; set; }
        public long Above { get; set; }
        public bool Released { get; private set; }
        public void Release() => Released = true;
    }

    private readonly List<Hold> _holds = [];
    private Hold? _armed;

    /// <summary>The next write (and everything later of the same change) is held until released.</summary>
    public Hold HoldNextWrite()
    {
        var h = new Hold();
        lock (_holds) _armed = h;
        return h;
    }

    private async Task Arm(Guid changeSetId, CancellationToken ct)
    {
        Hold? h;
        lock (_holds) { h = _armed; _armed = null; }
        if (h is null) return;
        h.ChangeSetId = changeSetId;
        h.Above = await inner.GetAuditHeadAsync(ct);
        lock (_holds) _holds.Add(h);
    }

    private bool Hidden(Guid changeSetId, long seq)
    {
        lock (_holds) return _holds.Any(h => !h.Released && h.ChangeSetId == changeSetId && seq > h.Above);
    }

    public async Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct)
    {
        await Arm(a.ChangeSetId, ct);
        await inner.InsertAsync(c, a, e, ct);
    }

    public async Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long v, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct)
    {
        await Arm(a.ChangeSetId, ct);
        return await inner.TryInsertWithAsync(c, a, e, o, v, oa, oe, ct);
    }

    public async Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct)
    {
        await Arm(a.ChangeSetId, ct);
        return await inner.TryUpdateAsync(n, v, a, e, ct);
    }

    private int _auditReads;

    /// <summary>How many times the audit log was read by Seq.</summary>
    public int AuditReads => Volatile.Read(ref _auditReads);

    public async Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long afterSeq, int limit, CancellationToken ct)
    {
        Interlocked.Increment(ref _auditReads);
        return (await inner.GetAuditAfterAsync(afterSeq, int.MaxValue, ct)).Where(p => !Hidden(p.ChangeSetId, p.Seq)).Take(limit).ToList();
    }

    public async Task<long> GetAuditHeadAsync(CancellationToken ct) =>
        (await inner.GetAuditAsync(ct)).Where(a => !Hidden(a.ChangeSetId, a.Seq)).Select(a => a.Seq).DefaultIfEmpty().Max();

    private int _changeReads;

    /// <summary>How many times a change was read.</summary>
    public int ChangeReads => Volatile.Read(ref _changeReads);

    public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct)
    {
        Interlocked.Increment(ref _changeReads);
        return inner.GetAsync(id, ct);
    }
    public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => inner.ListAsync(s, l, ct);
    public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) => inner.ListPageAsync(q, ct);
    public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => inner.ListDueAsync(now, l, ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => inner.GetAuditAsync(id, ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) => inner.GetAuditPageAsync(q, ct);
    public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long after, CancellationToken ct) => inner.GetEventsAsync(id, after, ct);
}

/// <summary>ADR 0017, design §7, U3-U5: GET /vetoable/events, one stream of everything a person may see.</summary>
public class EventsStreamTests
{
    public static readonly VetoableEventStreamOptions Defaults = new() { Poll = TimeSpan.FromMilliseconds(50) };
    public static readonly VetoableEventStreamOptions Fast = new()
    {
        Poll = TimeSpan.FromMilliseconds(50), KeepAlive = TimeSpan.FromMilliseconds(200), ResyncAfter = 3, FeedIdle = TimeSpan.FromMilliseconds(200),
    };

    private static WebShop Shop(bool holding = false) => new(b =>
    {
        if (!holding) return;
        b.Services.AddSingleton<EfChangeSetStore<ShopDb>>();
        b.Services.AddSingleton(sp => new HoldingStore(sp.GetRequiredService<EfChangeSetStore<ShopDb>>()));
        b.Services.AddSingleton<IChangeSetStore>(sp => sp.GetRequiredService<HoldingStore>());
    });

    private static ChangeSetService Service(WebShop shop) => shop.Services.GetRequiredService<ChangeSetService>();

    private static Task<ChangeSet> Propose(WebShop shop, string who = "jordan", decimal amount = 20m) =>
        Service(shop).ProposeAsync(
            shop.Services.GetRequiredService<ActionRegistry>().Call("refunds.issue", new { orderId = 1048, amount, reason = "damaged" }),
            Principal.Human(who), InitiatorKind.Human);

    private static async Task<long> Head(WebShop shop) =>
        (await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default)).Select(a => a.Seq).DefaultIfEmpty().Max();

    private static async Task<List<long>> SeqsOf(WebShop shop, Guid id) =>
        (await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default)).Where(a => a.ChangeSetId == id).Select(a => a.Seq).ToList();

    private static Guid ChangeOf(SseMessage m) => m.Json.GetProperty("changeSetId").GetGuid();

    [Fact]
    public async Task Ready_first_then_each_transition_with_its_seq_and_only_type_id_and_version()
    {
        await using var shop = Shop();
        var before = await Propose(shop);
        await using var priya = await SseReader.Open(shop, "priya");
        Assert.Equal(HttpStatusCode.OK, priya.Status);
        var ready = await priya.NextEvent();
        Assert.Equal("ready", ready.Event);
        Assert.Equal(await Head(shop), long.Parse(ready.Id!)); // without a cursor: from now
        Assert.Equal("{}", ready.Data);

        var cs = await Propose(shop);
        await Service(shop).ApproveAsync(cs.Id, Principal.Human("marcus"));
        var events = await priya.EventsUntil(await Head(shop));
        Assert.Equal(await SeqsOf(shop, cs.Id), events.Select(e => long.Parse(e.Id!))); // id = audit Seq
        Assert.All(events, e => Assert.Equal("changeset", e.Event));
        Assert.Equal(new[] { "vetoable.changeset.proposed", "vetoable.changeset.approval_added" }, events.Select(e => e.Json.GetProperty("type").GetString()));
        var cloudEvents = await shop.Services.GetRequiredService<IChangeSetStore>().GetEventsAsync(cs.Id, 0, default);
        Assert.Equal(cloudEvents.Select(e => (e.Type, e.Version)), events.Select(e => (e.Json.GetProperty("type").GetString()!, e.Json.GetProperty("version").GetInt64()))); // as ADR 0008
        Assert.Equal(new long[] { 1, 2 }, events.Select(e => e.Json.GetProperty("version").GetInt64()));
        Assert.All(events, e => Assert.Equal(cs.Id, ChangeOf(e)));
        Assert.DoesNotContain(events, e => ChangeOf(e) == before.Id); // older than the stream

        // U3: the payload is the documented schema and nothing more - no can*, values, reasons or status.
        var doc = OpenApiDocument.Contract();
        var schema = JsonNode.Parse("""{"$ref": "#/components/schemas/StreamChangeSetEvent"}""")!;
        Assert.All(events, e => Assert.Empty(SchemaCheck.Errors(doc, schema, e.Json)));
        Assert.All(events, e => Assert.Equal(3, e.Json.EnumerateObject().Count()));
    }

    [Fact]
    public async Task Agents_machines_and_strangers_get_401()
    {
        await using var shop = Shop();
        await using var anonymous = await SseReader.Open(shop, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.Status);
        await using var agent = await SseReader.Open(shop, null, token: shop.Token("jordan", actor: "agent:refunds"));
        Assert.Equal(HttpStatusCode.Unauthorized, agent.Status);
        await using var machine = await SseReader.Open(shop, null, token: shop.Token("svc", clientId: "svc"));
        Assert.Equal(HttpStatusCode.Unauthorized, machine.Status);
    }

    /// <summary>
    /// ADR 0016 §9 (merge requirement): with the vetoable:staff policy, a signed-in user who does not meet it - a shopper of the
    /// same site - gets 403 forbidden before the stream starts, and never holds one of the person's eight places.
    /// </summary>
    [Fact]
    public async Task With_the_staff_policy_a_user_who_is_not_staff_gets_403_before_the_stream_starts()
    {
        await using var shop = new WebShop(b => b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Staff, p => p.RequireRole("staff"))));
        shop.Users.Roles["jordan"].Add("staff");
        shop.Users.Roles["sam"] = ["support", "manager"]; // an approver's roles, not staff

        using var http = shop.Http(shop.Token("sam"));
        using var answer = await http.GetAsync("/vetoable/events", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Equal("application/problem+json", answer.Content.Headers.ContentType?.MediaType);
        Assert.Equal("forbidden", JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());

        await using var staff = await SseReader.Ready(shop, "jordan"); // staff pass
        var cs = await Propose(shop);
        Assert.Equal(cs.Id, ChangeOf(await staff.NextEvent()));
    }

    [Fact]
    public async Task A_reconnect_with_last_event_id_resumes_without_duplicates_or_gaps()
    {
        await using var shop = Shop();
        var start = await Head(shop);
        var received = new List<long>();
        var a = await Propose(shop);
        string lastId;
        await using (var first = await SseReader.Ready(shop, "priya", lastEventId: start.ToString()))
        {
            var b = await Propose(shop);
            await Service(shop).ApproveAsync(a.Id, Principal.Human("marcus"));
            received.AddRange((await first.EventsUntil(await Head(shop))).Select(e => long.Parse(e.Id!)));
            lastId = first.LastId!;
        }
        // Written while nobody listened.
        var c = await Propose(shop);
        var all = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default)).ToList();
        await Service(shop).RejectAsync(c.Id, Principal.Human("marcus"), "no");
        await using (var second = await SseReader.Ready(shop, "priya", lastEventId: lastId))
        {
            received.AddRange((await second.EventsUntil(await Head(shop))).Select(e => long.Parse(e.Id!)));
        }
        var expected = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default)).Where(e => e.Seq > start).Select(e => e.Seq);
        Assert.Equal(expected, received); // every entry once, in order: priya may approve them all
    }

    [Fact]
    public async Task An_event_about_a_change_the_person_cannot_see_is_never_sent()
    {
        await using var shop = Shop();
        shop.Users.Roles["dana"] = ["support"];
        await using var jordan = await SseReader.Ready(shop, "jordan");
        await using var dana = await SseReader.Ready(shop, "dana");
        await using var bob = await SseReader.Ready(shop, "bob");
        await using var priya = await SseReader.Ready(shop, "priya");

        var jordans = await Propose(shop, "jordan");
        var danas = await Propose(shop, "dana");
        await Service(shop).ApproveAsync(danas.Id, Principal.Human("priya"));
        var head = await Head(shop);

        Assert.Equal([jordans.Id], (await jordan.EventsUntil(head)).Select(ChangeOf));          // the author's own
        Assert.Equal([danas.Id, danas.Id], (await dana.EventsUntil(head)).Select(ChangeOf));
        Assert.Empty(await bob.EventsUntil(head));                                              // the cursor moves, nothing is said
        Assert.Equal(head, bob.Cursor);
        Assert.Equal([jordans.Id, danas.Id, danas.Id], (await priya.EventsUntil(head)).Select(ChangeOf)); // an approver
    }

    /// <summary>A resume from before the reader's window reads its own backlog: the same rights apply there.</summary>
    [Fact]
    public async Task A_backlog_read_on_resume_never_sends_a_change_the_person_cannot_see()
    {
        await using var shop = Shop();
        shop.Users.Roles["dana"] = ["support"];
        var start = await Head(shop);
        var jordans = await Propose(shop, "jordan");
        var danas = await Propose(shop, "dana");
        await Service(shop).ApproveAsync(danas.Id, Principal.Human("priya"));
        var head = await Head(shop);

        // No stream was open: the reader starts at the head, so these resumes read the backlog themselves.
        await using var jordan = await SseReader.Ready(shop, "jordan", lastEventId: start.ToString());
        Assert.Equal([jordans.Id], (await jordan.EventsUntil(head)).Select(ChangeOf));
        await using var bob = await SseReader.Ready(shop, "bob", lastEventId: start.ToString());
        Assert.Empty(await bob.EventsUntil(head));
        await using var priya = await SseReader.Ready(shop, "priya", lastEventId: start.ToString());
        Assert.Equal([jordans.Id, danas.Id, danas.Id], (await priya.EventsUntil(head)).Select(ChangeOf));
    }

    /// <summary>After EventSource gives up, a new one cannot set Last-Event-ID: the cursor may come as ?lastEventId=; the header wins.</summary>
    [Fact]
    public async Task The_cursor_may_come_as_a_query_parameter_and_the_header_wins()
    {
        await using var shop = Shop();
        var start = await Head(shop);
        var a = await Propose(shop);
        var b = await Propose(shop);
        var head = await Head(shop);

        await using var byQuery = await SseReader.Ready(shop, "priya", $"/vetoable/events?lastEventId={start}");
        Assert.Equal([a.Id, b.Id], (await byQuery.EventsUntil(head)).Select(ChangeOf));

        var afterA = (await SeqsOf(shop, a.Id))[0];
        await using var both = await SseReader.Ready(shop, "priya", $"/vetoable/events?lastEventId={start}", lastEventId: afterA.ToString());
        Assert.Equal([b.Id], (await both.EventsUntil(head)).Select(ChangeOf));

        await using var bad = await SseReader.Ready(shop, "priya", "/vetoable/events?lastEventId=abc");
        Assert.Equal("unknown-cursor", (await bad.NextEvent()).Json.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Rights_are_checked_when_each_event_is_sent_so_a_right_taken_mid_stream_stops_the_next_one()
    {
        await using var shop = Shop();
        await using var priya = await SseReader.Ready(shop, "priya");
        var a = await Propose(shop);
        Assert.Equal(a.Id, ChangeOf(await priya.NextEvent()));

        shop.Users.Roles["priya"].Clear(); // no longer a manager, the stream still open
        var b = await Propose(shop);
        await Service(shop).ApproveAsync(a.Id, Principal.Human("marcus"));
        Assert.Empty(await priya.EventsUntil(await Head(shop)));

        shop.Users.Roles["priya"].Add("manager"); // and back: rights are the ones at the moment of sending
        var c = await Propose(shop);
        Assert.Equal(c.Id, ChangeOf(await priya.NextEvent()));
        Assert.NotEqual(b.Id, c.Id);
    }

    [Fact]
    public async Task A_hole_that_fills_within_two_seconds_is_waited_for_and_sent_in_its_place()
    {
        await using var shop = Shop(holding: true);
        var store = shop.Services.GetRequiredService<HoldingStore>();
        await using var priya = await SseReader.Ready(shop, "priya");

        var hold = store.HoldNextWrite();
        var late = await Propose(shop);  // took its Seq, "not committed"
        var later = await Propose(shop); // committed after it
        Assert.DoesNotContain(await priya.During(TimeSpan.FromMilliseconds(800)), m => m.Event is not null); // waits at the hole
        hold.Release();
        var events = await priya.EventsUntil((await SeqsOf(shop, later.Id))[0]);
        Assert.Equal([late.Id, later.Id], events.Select(ChangeOf)); // in Seq order, nothing lost
    }

    [Fact]
    public async Task A_hole_that_does_not_fill_is_taken_for_a_rollback_after_two_seconds()
    {
        await using var shop = Shop(holding: true);
        var store = shop.Services.GetRequiredService<HoldingStore>();
        await using var priya = await SseReader.Ready(shop, "priya");

        var hold = store.HoldNextWrite();
        var lost = await Propose(shop);
        var later = await Propose(shop);
        var clock = Stopwatch.StartNew();
        var first = await priya.NextEvent(TimeSpan.FromSeconds(6));
        Assert.Equal(later.Id, ChangeOf(first));
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.7), TimeSpan.FromSeconds(4)); // waited ~2 s, not forever

        hold.Release(); // commits after the stream gave up on it: the written limit (ADR 0017)
        var next = await Propose(shop);
        Assert.Equal(next.Id, ChangeOf(await priya.NextEvent()));
        Assert.NotEqual(lost.Id, next.Id);
    }

    [Fact]
    public async Task A_stream_started_without_a_cursor_still_hears_a_transaction_in_flight_and_does_not_repeat_what_was_there()
    {
        await using var shop = Shop(holding: true);
        var store = shop.Services.GetRequiredService<HoldingStore>();
        var hold = store.HoldNextWrite();
        var inFlight = await Propose(shop);
        var committed = await Propose(shop);

        await using var priya = await SseReader.Ready(shop, "priya");
        Assert.True(priya.Cursor < (await SeqsOf(shop, committed.Id))[0]); // starts below the recent hole
        hold.Release();
        var after = await Propose(shop);
        var events = await priya.EventsUntil((await SeqsOf(shop, after.Id))[0]);
        Assert.Equal([inFlight.Id, after.Id], events.Select(ChangeOf)); // committed was already there: not repeated
    }

    [Fact]
    public async Task The_ninth_stream_of_a_person_evicts_the_oldest_and_the_others_stay_alive()
    {
        await using var shop = Shop();
        await using var bob = await SseReader.Ready(shop, "bob");
        var tabs = new List<SseReader>();
        try
        {
            for (var i = 0; i < 8; i++) tabs.Add(await SseReader.Ready(shop, "priya"));
            Assert.DoesNotContain(tabs, t => t.Ended);
            tabs.Add(await SseReader.Ready(shop, "priya")); // the 9th is never refused
            var evicted = await tabs[0].NextEvent();
            Assert.Equal("evicted", evicted.Event);
            Assert.Null(evicted.Id); // the cursor stays where it was
            await tabs[0].WaitEnded();

            var cs = await Propose(shop);
            foreach (var tab in tabs.Skip(1)) Assert.Equal(cs.Id, ChangeOf(await tab.NextEvent()));
            Assert.Empty(await bob.EventsUntil(await Head(shop))); // another person's stream: untouched, still moving
            Assert.False(bob.Ended);

            tabs.Add(await SseReader.Ready(shop, "priya")); // the 10th evicts the next oldest
            Assert.Equal("evicted", (await tabs[1].NextEvent()).Event);
        }
        finally
        {
            foreach (var t in tabs) await t.DisposeAsync();
        }
    }

    /// <summary>
    /// Review E3-1: one reader of the audit log per process, its entries fanned out to every open stream. Eight tabs of four
    /// people cost one log query per poll interval, not eight; each still gets exactly what its person may see.
    /// </summary>
    [Fact]
    public async Task Many_streams_share_one_reader_of_the_log_at_most_one_query_per_interval()
    {
        await using var shop = Shop(holding: true);
        shop.Users.Roles["dana"] = ["support"];
        var store = shop.Services.GetRequiredService<HoldingStore>();
        var tabs = new List<(string Who, SseReader Tab)>();
        try
        {
            foreach (var who in new[] { "priya", "priya", "marcus", "marcus", "jordan", "jordan", "dana", "bob" })
                tabs.Add((who, await SseReader.Ready(shop, who)));
            var jordans = await Propose(shop, "jordan");
            var danas = await Propose(shop, "dana");
            var before = store.AuditReads;
            var changeReads = store.ChangeReads;
            var clock = Stopwatch.StartNew();
            var head = await Head(shop);
            foreach (var (who, tab) in tabs)
            {
                var got = (await tab.EventsUntil(head)).Select(ChangeOf).ToList();
                Guid[] expected = who switch { "priya" or "marcus" => [jordans.Id, danas.Id], "jordan" => [jordans.Id], "dana" => [danas.Id], _ => [] };
                Assert.Equal(expected, got);
            }
            // Each change is read once for every stream, not once per stream (a stream reads it only if the reader's copy is gone).
            Assert.True(store.ChangeReads - changeReads <= 4, $"{store.ChangeReads - changeReads} change reads for 2 changes and {tabs.Count} streams");
            await Task.Delay(TimeSpan.FromSeconds(1));
            var reads = store.AuditReads - before;
            var intervals = clock.Elapsed / Defaults.Poll;
            Assert.True(reads <= intervals + 2, $"{reads} log reads in {intervals:0.#} intervals for {tabs.Count} streams");
        }
        finally
        {
            foreach (var (_, tab) in tabs) await tab.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_cursor_too_far_behind_or_not_this_servers_gets_a_resync_and_the_stream_goes_on()
    {
        await using var shop = Shop();
        var first = await Propose(shop);
        for (var i = 0; i < 4; i++) await Propose(shop);
        var head = await Head(shop);
        var start = (await SeqsOf(shop, first.Id))[0];

        await using (var behind = await SseReader.Ready(shop, "priya", "/fast/events", lastEventId: start.ToString()))
        {
            var resync = await behind.NextEvent();
            Assert.Equal("resync", resync.Event);
            Assert.Equal("too-far-behind", resync.Json.GetProperty("reason").GetString());
            Assert.Equal(head, long.Parse(resync.Id!)); // goes on from the head
            var cs = await Propose(shop);
            Assert.Equal(cs.Id, ChangeOf(await behind.NextEvent())); // the backlog is not sent, the live events are
        }
        foreach (var unknown in new[] { "abc", (head + 1000).ToString(), "-1" })
        {
            await using var other = await SseReader.Ready(shop, "priya", "/fast/events", lastEventId: unknown);
            var resync = await other.NextEvent();
            Assert.Equal("unknown-cursor", resync.Json.GetProperty("reason").GetString());
        }
        head = await Head(shop);
        await using var near = await SseReader.Ready(shop, "priya", "/fast/events", lastEventId: (head - 3).ToString());
        var backlog = await near.EventsUntil(head);
        Assert.Equal(3, backlog.Count); // within the limit: resumed, no resync
        Assert.All(backlog, e => Assert.Equal("changeset", e.Event));
    }

    [Fact]
    public async Task An_idle_stream_sends_a_keep_alive_comment()
    {
        await using var shop = Shop();
        await using var fast = await SseReader.Ready(shop, "priya", "/fast/events");
        var got = await fast.During(TimeSpan.FromSeconds(1));
        Assert.Contains(got, m => m.Comment);
        Assert.DoesNotContain(got, m => m.Event is not null);

        await using var normal = await SseReader.Ready(shop, "priya");
        Assert.DoesNotContain(await normal.During(TimeSpan.FromSeconds(1)), m => m.Comment); // 15 s by default
    }

    /// <summary>
    /// U5 (design §14): writers in parallel with transactions held up to 1.5 s, readers with different rights that drop and
    /// resume. Each reader gets exactly the entries it may see, in Seq order, none twice, none lost. The seed is printed.
    /// </summary>
    [Fact]
    public async Task Seeded_random_writers_and_resuming_readers_get_exactly_what_they_may_see()
    {
        var seed = Environment.TickCount;
        Console.WriteLine($"Seeded_random_writers seed={seed}");
        var rnd = new Random(seed);
        await using var shop = Shop(holding: true);
        shop.Users.Roles["dana"] = ["support"];
        var store = shop.Services.GetRequiredService<HoldingStore>();
        var start = (await store.GetAuditAsync(default)).Select(a => a.Seq).DefaultIfEmpty().Max();
        string[] people = ["jordan", "dana", "priya"];
        var got = people.ToDictionary(p => p, _ => new List<long>());
        var cursors = people.ToDictionary(p => p, _ => start.ToString());
        var readers = new Dictionary<string, SseReader>();
        foreach (var p in people) readers[p] = await SseReader.Ready(shop, p, lastEventId: cursors[p]);

        var open = new List<ChangeSet>();
        var releases = new List<Task>();
        for (var step = 0; step < 24; step++)
        {
            if (rnd.Next(4) == 0)
            {
                var hold = store.HoldNextWrite();
                releases.Add(Task.Delay(rnd.Next(100, 1200)).ContinueWith(_ => hold.Release()));
            }
            if (open.Count == 0 || rnd.Next(2) == 0) open.Add(await Propose(shop, rnd.Next(2) == 0 ? "jordan" : "dana", rnd.Next(1, 50)));
            else
            {
                var cs = open[rnd.Next(open.Count)];
                open.Remove(cs);
                if (rnd.Next(2) == 0) await Service(shop).ApproveAsync(cs.Id, Principal.Human("priya"));
                else await Service(shop).RejectAsync(cs.Id, Principal.Human("marcus"), "no");
            }
            var who = people[rnd.Next(people.Length)];
            if (rnd.Next(3) == 0)
            {
                // A tab drops and comes back with its last id.
                var r = readers[who];
                await Task.Delay(rnd.Next(0, 150));
                await r.DisposeAsync();
                while (await r.Next(TimeSpan.FromSeconds(1)) is { } m) // what had arrived before the drop
                    if (m.Event == "changeset") got[who].Add(long.Parse(m.Id!));
                cursors[who] = r.LastId ?? cursors[who];
                readers[who] = await SseReader.Ready(shop, who, lastEventId: cursors[who]);
            }
        }
        await Task.WhenAll(releases);
        var log = await store.GetAuditAsync(default);
        var head = log[^1].Seq;
        var authors = new Dictionary<Guid, string>();
        foreach (var a in log) if (a.Event == "Proposed") authors[a.ChangeSetId] = a.ActorId;
        foreach (var p in people)
        {
            got[p].AddRange((await readers[p].EventsUntil(head, TimeSpan.FromSeconds(15))).Where(m => m.Event == "changeset").Select(m => long.Parse(m.Id!)));
            await readers[p].DisposeAsync();
            var expected = log.Where(a => a.Seq > start && (p == "priya" || authors[a.ChangeSetId].EndsWith(p))).Select(a => a.Seq).ToList();
            Assert.True(expected.SequenceEqual(got[p]), $"seed {seed}, {p}: expected [{string.Join(",", expected)}], got [{string.Join(",", got[p])}]");
        }
    }
}
