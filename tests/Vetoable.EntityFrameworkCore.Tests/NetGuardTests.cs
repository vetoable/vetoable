using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>A real SMTP server on 127.0.0.1: counts every connection it accepts and every byte it reads.</summary>
public sealed class SmtpSink : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private int _accepted, _bytes;
    public int Accepted => _accepted;
    public int Bytes => _bytes;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public SmtpSink()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                Interlocked.Increment(ref _accepted);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var s = c.GetStream();
                        await s.WriteAsync("220 sink ESMTP\r\n"u8.ToArray());
                        var buf = new byte[4096]; int n;
                        while ((n = await s.ReadAsync(buf)) > 0)
                        {
                            Interlocked.Add(ref _bytes, n);
                            var line = System.Text.Encoding.ASCII.GetString(buf, 0, n);
                            await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes(line.StartsWith("DATA") ? "354 go\r\n" : line.StartsWith("QUIT") ? "221 bye\r\n" : "250 ok\r\n"));
                        }
                    }
                    catch (Exception) { }
                });
            }
        });
    }

    /// <summary>
    /// Waits until the server has counted this many connections, for at most 30 s. A connect returns when the system has queued
    /// it; the server counts it when its accept loop gets there, and a loaded machine needs more than any fixed time for that.
    /// </summary>
    public async Task WaitForAccepted(int count)
    {
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); Accepted < count && waited.Elapsed < TimeSpan.FromSeconds(30);) await Task.Delay(20);
    }

    public void Dispose() => _listener.Stop();
}

/// <summary>Actions that try to reach the network, each a way an app really does it.</summary>
public sealed class NetActions(ShopDb db, IVetoableOutbox outbox)
{
    public static int Port;

    /// <summary>The test completes it once the dry run has returned: only then does net.late connect.</summary>
    public static TaskCompletionSource AfterTheRun = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task Touch(CancellationToken ct) // a real change, so a draft is made when nothing is refused
    {
        (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "Notified";
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("net.smtp")]
    public async Task Smtp(CancellationToken ct)
    {
        await Touch(ct);
        using var smtp = new System.Net.Mail.SmtpClient("localhost", Port);
        smtp.Send("shop@x.test", "customer@x.test", "Refund", "secret body");
    }

    [AgentAction("net.mailkit")]
    public async Task MailKitSend(CancellationToken ct)
    {
        await Touch(ct);
        using var mk = new MailKit.Net.Smtp.SmtpClient();
        await mk.ConnectAsync("localhost", Port, MailKit.Security.SecureSocketOptions.None, ct);
        var m = new MimeKit.MimeMessage();
        m.From.Add(MimeKit.MailboxAddress.Parse("shop@x.test"));
        m.To.Add(MimeKit.MailboxAddress.Parse("customer@x.test"));
        m.Body = new MimeKit.TextPart("plain") { Text = "secret" };
        await mk.SendAsync(m, ct);
    }

    [AgentAction("net.tcp_ip")]
    public async Task TcpByIp(CancellationToken ct)
    {
        await Touch(ct);
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, Port, ct);
        await c.GetStream().WriteAsync("HELO x\r\n"u8.ToArray(), ct);
    }

    [AgentAction("net.caught")]
    public async Task Caught(CancellationToken ct)
    {
        await Touch(ct);
        try { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, Port, ct); } catch (Exception) { /* an app that swallows errors */ }
    }

    [AgentAction("net.branches")]
    public async Task Branches(CancellationToken ct)
    {
        await Touch(ct);
        Parallel.ForEach(Enumerable.Range(0, 2), _ => { using var c = new TcpClient(); c.Connect(IPAddress.Loopback, Port); });
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, Port, ct); }));
    }

    /// <summary>Connects before its first await: on the caller's thread, if the runner did not start it on its own.</summary>
    [AgentAction("net.sync_first")]
    public Task SyncFirst()
    {
        using var c = new TcpClient();
        c.Connect(IPAddress.Loopback, Port);
        return Task.CompletedTask;
    }

    [AgentAction("net.late")]
    public async Task Late(CancellationToken ct)
    {
        await Touch(ct);
        // Fire and forget. It waits for the test's word, not for a fixed time: a connect while a slow dry run is still closing is
        // another case (refused during the run), and no fixed time is long enough on a loaded machine.
        var afterTheRun = AfterTheRun.Task;
        _ = Task.Run(async () => { await afterTheRun; using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, Port); });
    }

    [AgentAction("net.outbox")]
    public async Task ByOutbox(CancellationToken ct)
    {
        await Touch(ct);
        outbox.Enqueue("mail", "Tell the customer");
    }
}

/// <summary>Delivers "mail" effects over a real connection: delivery runs outside any run (ADR 0018 §9).</summary>
public sealed class SinkMailer : IVetoableEffectHandler
{
    public string Kind => "mail";
    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, NetActions.Port, ct);
    }
}

/// <summary>ADR 0018: nothing leaves a run - refused before the connect, the runner answers, the ceiling, late connects.</summary>
[Collection("net-guard")]
public class NetGuardTests : IDisposable
{
    private readonly SmtpSink _sink = new();
    private static readonly Principal Sam = Principal.Human("sam");

    public NetGuardTests()
    {
        NetActions.Port = _sink.Port;
        NetGuard.SetParkedForTests(0); // each test parks threads on purpose
    }

    public void Dispose() => _sink.Dispose();

    private static Shop Shop(Action<IServiceCollection>? extra = null) =>
        new(autoApply: true, extra: s => { s.AddScoped<NetActions>(); extra?.Invoke(s); }, configureVetoable: v => v.AddActions<NetActions>());

    /// <summary>What a failure needs to be read without a rerun: the receiver's side and the guard's.</summary>
    private string Seen() =>
        $"SMTP receiver: {_sink.Accepted} connection(s), {_sink.Bytes} byte(s); guard: {NetGuard.Parked} parked of {NetGuard.Ceiling}, "
        + $"listening: {NetGuard.Listening}; last connect/lookup it heard: {NetGuard.LastSeen ?? "none"}";

    private async Task<VetoableException> Refused(Shop shop, string action)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // On its own thread: if a runner ever parked the thread it runs on, this test fails in 10 s instead of hanging.
        VetoableException? ex = null;
        try
        {
            await Task.Run(() => shop.Vetoable.ProposeAsync(shop.Actions.Call(action, new { }), Sam, InitiatorKind.Human)).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (VetoableException refused) { ex = refused; }
        catch (Exception other) { Assert.Fail($"{action} failed with {other.GetType().Name}: {other.Message}. {Seen()}"); }
        Assert.True(ex is not null, $"{action} was proposed: nothing refused it. {Seen()}");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"the runner waited {sw.Elapsed}. {Seen()}"); // it never waits for the parked thread
        await Task.Delay(500); // anything that would have left has left by now
        Assert.True((_sink.Accepted, _sink.Bytes) == (0, 0), $"{action} reached the network. {Seen()}");
        Assert.Empty(shop.Query(db => db.Set<ChangeSetRow>().ToList())); // no draft
        Assert.True(ex!.Message.Contains("tried to reach", StringComparison.Ordinal) || ex.Message.Contains("stopped", StringComparison.Ordinal), $"{ex.Message} {Seen()}");
        return ex;
    }

    [Fact]
    public async Task SmtpClient_sends_nothing_from_a_dry_run()
    {
        await using var shop = Shop();
        var ex = await Refused(shop, "net.smtp");
        const string expected = "net.smtp tried to reach localhost during a change. Send it through the outbox (outbox.Enqueue), which delivers only after approval.";
        Assert.True(ex.Message == expected, $"{ex.Message} {Seen()}");
    }

    [Fact]
    public async Task MailKit_sends_nothing_from_a_dry_run()
    {
        await using var shop = Shop();
        var ex = await Refused(shop, "net.mailkit");
        Assert.True(ex.Message.Contains("tried to reach localhost", StringComparison.Ordinal), $"{ex.Message} {Seen()}");
    }

    [Fact]
    public async Task A_socket_to_an_address_is_refused_with_the_address()
    {
        await using var shop = Shop();
        Assert.Contains($"tried to reach 127.0.0.1:{_sink.Port}", (await Refused(shop, "net.tcp_ip")).Message);
    }

    [Fact]
    public async Task Catching_the_failure_changes_nothing_and_branches_are_refused_too()
    {
        await using var shop = Shop();
        await Refused(shop, "net.caught");
        await Refused(shop, "net.branches");
    }

    [Fact]
    public async Task A_connect_before_the_first_await_parks_the_actions_thread_never_the_runners()
    {
        await using var shop = Shop();
        await Refused(shop, "net.sync_first");
    }

    [Fact]
    public async Task Outside_a_run_the_same_server_is_reached_and_parked_threads_block_no_one()
    {
        await using var shop = Shop();
        await Refused(shop, "net.tcp_ip");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 50).Select(async _ => { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, _sink.Port); }));
        var connected = sw.Elapsed; // every connect returned: nothing waited for the parked thread
        await _sink.WaitForAccepted(50); // the count itself, not a fixed time
        Assert.Equal(50, _sink.Accepted); // the test can fail: this server does count
        // The failure diagnostic heard these too, off any run (a test that sees a byte leave prints it).
        Assert.Matches(@"^ConnectStart 127\.0\.0\.1:\d+, run flow: no, own database: no, declared read: no$", NetGuard.LastSeen);
        Assert.True(connected < TimeSpan.FromSeconds(3), connected.ToString());
        await using var other = Shop(); // and other runs go on
        Assert.Equal(ChangeSetStatus.Pending, (await other.Vetoable.ProposeAsync(other.Actions.Call("net.outbox", new { }), Sam, InitiatorKind.Human)).Status);
    }

    [Fact]
    public async Task A_connect_after_the_dry_run_fails_the_change_it_made()
    {
        await using var shop = Shop();
        var go = NetActions.AfterTheRun = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("net.late", new { }), Sam, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Pending, cs.Status);
        go.SetResult(); // the dry run has returned and its change is stored: now the action's forgotten task connects
        ChangeSet? now = null;
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); now?.Status != ChangeSetStatus.Failed && waited.Elapsed < TimeSpan.FromSeconds(30);)
        {
            await Task.Delay(100);
            now = await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default);
        }
        Assert.True(now!.Status == ChangeSetStatus.Failed, $"the change is {now.Status}. {Seen()}");
        Assert.Contains($"tried to reach 127.0.0.1:{_sink.Port}", now.StatusReason);
        Assert.Equal(0, _sink.Accepted);
    }

    [Fact]
    public async Task Past_the_ceiling_no_run_starts_until_a_restart()
    {
        await using var shop = Shop();
        NetGuard.SetParkedForTests(NetGuard.MaxParked - 1);
        await Refused(shop, "net.tcp_ip"); // the fourth
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("net.outbox", new { }), Sam, InitiatorKind.Human));
        Assert.Contains("Restart the application", ex.Message);
        Assert.Contains(shop.Services.GetRequiredService<VetoableHealth>().Warnings, w => w.Contains("until the application restarts"));
        // The log names the address; the settings page gets the same warning without it (ADR 0030 §4).
        var health = shop.Services.GetRequiredService<VetoableHealth>();
        Assert.Contains(health.Warnings, w => w.Contains($"tried to reach 127.0.0.1:{_sink.Port}"));
        var shown = health.ForPeople.Where(e => e.Kind == "warning").Select(e => e.Text).ToList();
        Assert.Contains(shown, w => w.Contains("net.tcp_ip tried to reach another system while it ran.") && w.Contains("until the application restarts"));
        Assert.DoesNotContain(shown, w => w.Contains("127.0.0.1") || w.Contains(_sink.Port.ToString()));
    }

    [Fact]
    public async Task Approved_effects_are_delivered_over_the_network_outside_any_run()
    {
        await using var shop = Shop(s => { s.AddSingleton<IVetoableEffectHandler, SinkMailer>(); s.AddVetoableBackground<ShopDb>(); });
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("net.outbox", new { }), Sam, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"))).Status);
        var d = new VetoableDispatcher<ShopDb>(shop.Services.GetRequiredService<IServiceScopeFactory>(), shop.Services.GetRequiredService<IVetoableClock>(),
            shop.Services.GetRequiredService<VetoableBackgroundOptions>());
        for (var i = 0; i < 5; i++) await d.DispatchOnceAsync(default);
        await _sink.WaitForAccepted(1);
        Assert.Equal(1, _sink.Accepted);
    }

    [Fact]
    public async Task The_canary_proves_a_connect_and_a_lookup_are_refused()
    {
        await using var shop = Shop();
        using var scope = shop.Services.CreateScope();
        Assert.Null(Canary.NetworkNotRefused(scope.ServiceProvider.GetRequiredService<ShopDb>()));
        Assert.Equal(0, NetGuard.Parked); // the canary's threads are let go
    }

    [Fact]
    public async Task With_the_event_sources_off_the_canary_says_what_was_not_refused()
    {
        await using var shop = Shop();
        using var scope = shop.Services.CreateScope();
        NetGuard.DeafForTests = true;
        try
        {
            Assert.Equal("a connection to 127.0.0.1 was not refused; a name lookup was not refused",
                Canary.NetworkNotRefused(scope.ServiceProvider.GetRequiredService<ShopDb>()));
        }
        finally { NetGuard.DeafForTests = false; }
    }

    [Fact]
    public async Task While_the_run_has_its_transaction_the_own_database_window_lets_nothing_through()
    {
        await using var shop = Shop();
        using var scope = shop.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        NetGuard.EnsureListening(null);
        async Task<(bool Refused, int Accepted)> BranchConnects(bool hasTransaction)
        {
            var run = new VetoableRun(db, "net.window") { HasTransaction = hasTransaction };
            Interlocked.Increment(ref run.OwnOpenings); // the run's own connection is (re)opening right now
            var before = _sink.Accepted;
            using (VetoableRun.Enter(run))
                _ = Task.Run(() => { using var c = new TcpClient(); c.Connect(IPAddress.Loopback, _sink.Port); }); // a parallel branch
            // The branch ends in one of two ways: the guard refuses it, or the server counts its connection. Wait for either, not
            // for a fixed time (the branch may start late on a loaded machine), then give the other one time to show up as well.
            for (var waited = System.Diagnostics.Stopwatch.StartNew(); !run.NetworkRefused.Task.IsCompleted && _sink.Accepted == before && waited.Elapsed < TimeSpan.FromSeconds(30);)
                await Task.Delay(20);
            await Task.Delay(300);
            run.Phase = RunPhase.Closed;
            return (run.NetworkRefused.Task.IsCompleted, _sink.Accepted - before);
        }
        Assert.Equal((true, 0), await BranchConnects(hasTransaction: true));   // every run: its transaction is begun before it starts
        Assert.Equal((false, 1), await BranchConnects(hasTransaction: false)); // only an open before the transaction uses the window
    }

    [Theory]
    [InlineData("InterNetworkV6:28:{206,170,0,0,0,0,0,0,0,0,0,0,0,0,0,0,255,255,127,0,0,1,0,0,0,0}", "127.0.0.1:52906")]
    [InlineData("InterNetwork:16:{0,25,10,1,2,3,0,0,0,0,0,0,0,0}", "10.1.2.3:25")]
    [InlineData("Unix:110:{47,116,109,112}", "a Unix socket")]
    [InlineData("garbage", null)]
    public void The_address_in_the_message_comes_from_the_socket_address_text(string text, string? shown) =>
        Assert.Equal(shown, NetGuard.Address(text));
}

[CollectionDefinition("net-guard", DisableParallelization = true)]
public class NetGuardCollection;
