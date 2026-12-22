using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Vetoable.NetGuardMechanism.Tests;

/// <summary>The run marker: an AsyncLocal, as VetoableRun.Current is.</summary>
internal static class Marker { public static readonly AsyncLocal<string?> Run = new(); }

/// <summary>What NetGuard does, alone: hear ConnectStart / ResolutionStart and park a marked thread forever.</summary>
internal sealed class Parker : EventListener
{
    public static readonly Parker Instance = new();
    public readonly ConcurrentDictionary<string, (string Event, int Thread, string? Payload)> Seen = new();
    protected override void OnEventSourceCreated(EventSource s)
    {
        if (s.Name is "System.Net.Sockets" or "System.Net.NameResolution") EnableEvents(s, EventLevel.Informational, EventKeywords.All);
    }
    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName is not ("ConnectStart" or "ResolutionStart") || Marker.Run.Value is not { } m) return;
        Seen[m] = (e.EventName, Environment.CurrentManagedThreadId, e.Payload is { Count: > 0 } p ? p[0]?.ToString() : null);
        new ManualResetEventSlim(false).Wait(); // forever
    }
}

internal sealed class Sink : IDisposable
{
    private readonly TcpListener _l = new(IPAddress.Loopback, 0);
    private int _accepted, _bytes;
    public int Accepted => _accepted;
    public int Bytes => _bytes;
    public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;
    public Sink()
    {
        _l.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c;
                try { c = await _l.AcceptTcpClientAsync(); } catch (Exception) { return; }
                Interlocked.Increment(ref _accepted);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var s = c.GetStream();
                        await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes("220 sink\r\n"));
                        var buf = new byte[4096]; int n;
                        while ((n = await s.ReadAsync(buf, 0, buf.Length)) > 0) { Interlocked.Add(ref _bytes, n); await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes("250 ok\r\n")); }
                    }
                    catch (Exception) { }
                });
            }
        });
    }
    public void Dispose() => _l.Stop();
}

/// <summary>ADR 0018 §1, per target framework: the events fire on the caller, before the system call, with its AsyncLocal.</summary>
public class MechanismTests
{
    static MechanismTests() => _ = Parker.Instance;

    private static (Task Task, int Thread) Marked(string name, Func<Task> work)
    {
        var thread = 0;
        using var started = new ManualResetEventSlim();
        var t = Task.Run(async () => { Marker.Run.Value = name; thread = Environment.CurrentManagedThreadId; started.Set(); await work(); });
        started.Wait();
        return (t, thread);
    }

    private static async Task<(string Event, int Thread, string? Payload)> Parked(string name)
    {
        for (var i = 0; i < 50 && !Parker.Instance.Seen.ContainsKey(name); i++) await Task.Delay(50);
        await Task.Delay(500); // anything that would have left has left
        return Assert.Contains(name, (IDictionary<string, (string, int, string?)>)Parker.Instance.Seen);
    }

    [Fact]
    public async Task A_connect_to_an_address_is_heard_on_the_caller_before_it_happens()
    {
        using var sink = new Sink();
        var name = Guid.NewGuid().ToString();
        var (t, thread) = Marked(name, async () => { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, sink.Port); });
        var seen = await Parked(name);
        Assert.Equal(("ConnectStart", thread), (seen.Event, seen.Thread));
        Assert.False(t.IsCompleted);
        Assert.Equal(0, sink.Accepted);
    }

    [Fact]
    public async Task SmtpClient_and_MailKit_send_nothing()
    {
        using var sink = new Sink();
        var smtp = Guid.NewGuid().ToString();
        Marked(smtp, () => { using var c = new System.Net.Mail.SmtpClient("localhost", sink.Port); c.Send("a@x.test", "b@x.test", "s", "secret"); return Task.CompletedTask; });
        Assert.Equal(("ResolutionStart", "localhost"), ((await Parked(smtp)).Event, (await Parked(smtp)).Payload));
        var mailkit = Guid.NewGuid().ToString();
        Marked(mailkit, async () => { using var c = new MailKit.Net.Smtp.SmtpClient(); await c.ConnectAsync("localhost", sink.Port, MailKit.Security.SecureSocketOptions.None); });
        Assert.Equal("ResolutionStart", (await Parked(mailkit)).Event);
        Assert.Equal((0, 0), (sink.Accepted, sink.Bytes));
    }

    [Fact]
    public async Task A_lookup_is_heard_before_it_happens_and_the_marker_flows_into_nested_tasks()
    {
        var dns = Guid.NewGuid().ToString();
        var (t, thread) = Marked(dns, async () => await Task.Run(() => Dns.GetHostAddressesAsync("vetoable-canary.invalid")));
        var seen = await Parked(dns);
        Assert.Equal(("ResolutionStart", "vetoable-canary.invalid"), (seen.Event, seen.Payload));
        Assert.False(t.IsCompleted);
    }

    [Fact]
    public async Task A_parked_thread_blocks_no_other_connect()
    {
        using var sink = new Sink();
        var name = Guid.NewGuid().ToString();
        Marked(name, async () => { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, sink.Port); });
        await Parked(name);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ => { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, sink.Port); }))
            .WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(300);
        Assert.Equal(20, sink.Accepted);
    }
}
