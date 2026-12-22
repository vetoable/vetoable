using System.Diagnostics.Tracing;
using System.Net;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Nothing leaves a run (ADR 0018): every managed connect (System.Net.Sockets/ConnectStart) and name lookup
/// (System.Net.NameResolution/ResolutionStart) on a run's flow, outside the windows of its own database opening and of a
/// declared HTTP read, is refused before the system call. An exception from an EventListener is swallowed by EventSource,
/// so the thread is parked forever instead: no connection, no byte. The runner answers on its own (it never waits for the
/// action once refused). A connect after the run closed fails the change that run produced, if it still waits.
/// </summary>
internal sealed class NetGuard : EventListener
{
    public const int MaxParked = 4;

    /// <summary>The ceiling in force: <see cref="MaxParked"/>; a test suite that refuses on purpose many times raises it.</summary>
    internal static int Ceiling { get; set; } = MaxParked;
    private static readonly object Gate = new();
    private static NetGuard? _instance;
    private static int _parked;
    private static VetoableHealth? _health;

    /// <summary>The app's health the guards report to (set by the first run).</summary>
    internal static VetoableHealth? Health => _health;
    private int _sources;

    /// <summary>Threads parked in this process: each one stays until the application restarts.</summary>
    public static int Parked => _parked;

    /// <summary>Tests park threads on purpose, many in one process: they set the count the ceiling sees.</summary>
    internal static void SetParkedForTests(int parked) => Interlocked.Exchange(ref _parked, parked);

    /// <summary>Tests stand in for switched-off event sources (EventSourceSupport=false): the listener hears nothing.</summary>
    internal static bool DeafForTests { get; set; }

    private sealed record Heard(string Event, string? Payload, bool RunFlow, bool OwnDatabase, bool DeclaredRead);
    private static Heard? _lastSeen; // formatted only when read: a connect of the app's own pays one small allocation

    /// <summary>
    /// The last connect or name lookup this listener heard, anywhere in the process, for a failure message (a test that sees a
    /// byte leave says what the guard saw): "ConnectStart 127.0.0.1:2525, run flow: yes, own database: no". Null before the first.
    /// </summary>
    internal static string? LastSeen => Volatile.Read(ref _lastSeen) is { } h
        ? $"{h.Event} {(h.Event == "ResolutionStart" ? h.Payload : Address(h.Payload)) ?? "?"}, run flow: {(h.RunFlow ? "yes" : "no")}, "
          + $"own database: {(h.OwnDatabase ? "yes" : "no")}, declared read: {(h.DeclaredRead ? "yes" : "no")}"
        : null;

    /// <summary>Both event sources are enabled for this listener (the canary proves they also fire).</summary>
    public static bool Listening => _instance is { _sources: >= 2 };

    public static void EnsureListening(VetoableHealth? health)
    {
        if (health is not null) _health = health;
        if (_instance is not null) return;
        lock (Gate) _instance ??= new NetGuard();
    }

    /// <summary>Refuses a new run once <see cref="MaxParked"/> threads are parked (ADR 0018 §6).</summary>
    public static void ThrowIfExhausted()
    {
        if (_parked >= Ceiling)
            throw new VetoableException($"Vetoable stopped {_parked} actions that tried to reach the network; their threads stay stopped until the application restarts. Restart the application to make changes again.");
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name is "System.Net.Sockets" or "System.Net.NameResolution")
        {
            EnableEvents(source, EventLevel.Informational, EventKeywords.All);
            Interlocked.Increment(ref _sources);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName is not ("ConnectStart" or "ResolutionStart") || DeafForTests) return;
        var run = VetoableRun.Current; // the app's own work when null: one AsyncLocal read
        var payload = e.Payload is { Count: > 0 } p ? p[0] as string : null;
        var declared = VetoableRun.InHttpRead;
        Volatile.Write(ref _lastSeen, new Heard(e.EventName, payload, run is not null, run?.OpeningOwnConnection == true, declared));
        if (run is null) return;
        if (run.OpeningOwnConnection || declared) return; // the run's own database, a declared read
        var target = e.EventName == "ResolutionStart" ? payload : Address(payload);
        const string how = "Send it through the outbox (outbox.Enqueue), which delivers only after approval.";
        // The address is for the log and the run; the settings page says only that it happened (ADR 0030 §4).
        Refuse(run, $"{run.ActionName} tried to reach {target ?? "another system"} during a change. " + how,
            $"{run.ActionName} tried to reach another system while it ran. " + how);
    }

    private static void Refuse(VetoableRun run, string text, string shown)
    {
        if (run.CanaryGate is { } canary) // the startup canary: proven, then let go (it connects only to itself)
        {
            run.NetworkRefused.TrySetResult(text);
            canary.Wait();
            return;
        }
        if (run.Phase == RunPhase.Closed) run.RefusedLate(text);
        else run.NetworkRefused.TrySetResult(text);
        var parked = Interlocked.Increment(ref _parked);
        var after = $" Its thread is stopped until the application restarts ({parked} of {Ceiling}).";
        _health?.Warn(text + after, shown + after);
        new ManualResetEventSlim(false).Wait(); // forever: the connect below never runs
    }

    /// <summary>
    /// "InterNetworkV6:28:{port,port,flow x4,address x16,scope x4}" / "InterNetwork:16:{port,port,address x4,...}" (the text of a
    /// SocketAddress, ADR 0018 spike) → "127.0.0.1:52906"; only for the message - the refusal never depends on it.
    /// </summary>
    internal static string? Address(string? socketAddress)
    {
        if (socketAddress is null) return null;
        if (socketAddress.StartsWith("Unix", StringComparison.Ordinal)) return "a Unix socket";
        try
        {
            var open = socketAddress.IndexOf('{');
            var bytes = socketAddress[(open + 1)..socketAddress.IndexOf('}')].Split(',').Select(byte.Parse).ToArray();
            var port = bytes[0] << 8 | bytes[1];
            var ip = socketAddress.StartsWith("InterNetworkV6", StringComparison.Ordinal) ? new IPAddress(bytes[6..22]) : new IPAddress(bytes[2..6]);
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return new IPEndPoint(ip, port).ToString();
        }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or ArgumentException or OverflowException) { return null; }
    }
}
