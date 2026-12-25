using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>A tiny local server that counts what reached it.</summary>
public sealed class CountingServer : IDisposable
{
    private readonly HttpListener _listener;
    public int Hits;
    public string Url { get; }

    /// <param name="host">The name callers use: 127.0.0.1 and localhost are two hosts to the guard.</param>
    /// <param name="redirectTo">Answers every request with 302 to this URL instead.</param>
    public CountingServer(string host = "127.0.0.1", string? redirectTo = null)
    {
        // A free port is found by taking one and letting it go, so another process can take it before this listener does
        // ("Address already in use" when two test runs share the machine). Then another port is tried.
        for (var attempt = 1; ; attempt++)
        {
            var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://{host}:{port}/");
            try { listener.Start(); }
            catch (HttpListenerException) when (attempt < 20) { listener.Close(); continue; }
            (_listener, Url) = (listener, $"http://{host}:{port}/");
            break;
        }
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                try
                {
                    var ctx = await _listener.GetContextAsync();
                    Interlocked.Increment(ref Hits);
                    if (redirectTo is not null) { ctx.Response.Redirect(redirectTo); ctx.Response.Close(); continue; }
                    ctx.Response.StatusCode = 200;
                    await using (var w = new StreamWriter(ctx.Response.OutputStream)) await w.WriteAsync("1.25");
                }
                catch (Exception) { return; }
            }
        });
    }

    public void Dispose() { _listener.Stop(); _listener.Close(); }
}

public sealed class HttpActions(ShopDb db, IHttpClientFactory http)
{
    public static string Url = "";

    [AgentAction("h.pay_out")]
    public async Task PayOut(int orderId, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "Paid out";
        await http.CreateClient().PostAsync(Url + "payments", new StringContent("{\"amount\":20}"), ct); // a real side effect
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("h.pay_out_quietly")]
    public async Task PayOutQuietly(int orderId, CancellationToken ct)
    {
        try { using var raw = new HttpClient(); await raw.PostAsync(Url + "payments", new StringContent("x"), ct); }
        catch (Exception) { /* "best effort" */ }
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "Paid out";
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Calls the other system only when it is applied, not in the dry run.</summary>
    public static bool PayNow;

    [AgentAction("h.pay_on_apply")]
    public async Task PayOnApply(int orderId, CancellationToken ct)
    {
        if (PayNow) await http.CreateClient().PostAsync(Url + "payments", new StringContent("{\"amount\":20}"), ct);
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "Paid out";
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("h.rate")]
    public async Task UseRate(int orderId, CancellationToken ct)
    {
        var rate = await http.CreateClient().GetStringAsync(Url + "rate", ct);
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "Rate " + rate;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Sprint 5, T11.1 (ADR 0012): no HTTP call leaves a dry run or an apply, except declared reads.</summary>
public class HttpGuardTests
{
    private static Shop Make(CountingServer server, Action<VetoableBuilder>? more = null)
    {
        HttpActions.Url = server.Url;
        return new Shop(true, extra: s => { s.AddHttpClient(); s.AddScoped<HttpActions>(); },
            configureVetoable: v => { v.AddActions<HttpActions>(); more?.Invoke(v); });
    }

    [Fact]
    public async Task A_call_to_another_system_is_refused_before_it_leaves()
    {
        using var server = new CountingServer();
        await using var shop = Make(server);
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("h.pay_out", new { orderId = 1048 }), Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Contains("IVetoableOutbox", ex.Message);
        Assert.Equal(0, server.Hits); // nothing reached the payment system
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }

    [Fact]
    public async Task A_refused_call_the_action_caught_still_refuses_the_change()
    {
        using var server = new CountingServer();
        await using var shop = Make(server);
        await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("h.pay_out_quietly", new { orderId = 1048 }), Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Equal(0, server.Hits);
    }

    [Fact]
    public async Task A_read_is_refused_until_its_host_is_declared_then_it_works()
    {
        using var server = new CountingServer();
        await using (var shop = Make(server))
        {
            var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
                shop.Vetoable.ProposeAsync(shop.Actions.Call("h.rate", new { orderId = 1048 }), Principal.Human("jordan"), InitiatorKind.Human));
            Assert.Contains("AllowHttpRead(\"127.0.0.1\")", ex.Message);
        }
        await using var allowed = Make(server, v => v.AllowHttpRead("127.0.0.1"));
        var cs = await allowed.Vetoable.ProposeAsync(allowed.Actions.Call("h.rate", new { orderId = 1048 }), Principal.Human("jordan"), InitiatorKind.Human);
        Assert.Contains(cs.Diff.Changes.Single().Fields, f => f.After == "Rate 1.25");
    }

    [Fact]
    public async Task A_declared_read_host_never_allows_a_write()
    {
        using var server = new CountingServer();
        await using var shop = Make(server, v => v.AllowHttpRead("127.0.0.1"));
        await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("h.pay_out", new { orderId = 1048 }), Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Equal(0, server.Hits);
    }

    [Fact]
    public async Task A_call_made_only_when_the_change_is_applied_is_refused_and_nothing_is_applied()
    {
        using var server = new CountingServer();
        await using var shop = Make(server);
        HttpActions.PayNow = false;
        try
        {
            var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("h.pay_on_apply", new { orderId = 1048 }), Principal.Human("jordan"), InitiatorKind.Human);
            HttpActions.PayNow = true; // the code now calls out: in the apply run, inside its transaction
            ChangeSet after = cs;
            for (var i = 0; i < cs.RequiredApprovals; i++) after = await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human($"approver{i}"));
            Assert.Equal(ChangeSetStatus.Failed, after.Status);
            Assert.Contains("IVetoableOutbox", after.StatusReason);
            Assert.Equal(0, server.Hits);
            Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        }
        finally { HttpActions.PayNow = false; }
    }

    [Fact]
    public async Task A_declared_read_host_that_redirects_to_another_host_is_refused_there()
    {
        using var elsewhere = new CountingServer(host: "localhost");
        using var declared = new CountingServer(redirectTo: elsewhere.Url + "rate");
        await using var shop = Make(declared, v => v.AllowHttpRead("127.0.0.1"));
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("h.rate", new { orderId = 1048 }), Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Contains("localhost", ex.Message);
        Assert.Equal(1, declared.Hits);
        Assert.Equal(0, elsewhere.Hits); // the redirect never reached the undeclared host
    }

    [Fact]
    public async Task Outside_a_run_the_app_calls_whatever_it_likes()
    {
        using var server = new CountingServer();
        await using var shop = Make(server);
        using var scope = shop.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<HttpActions>().PayOut(1048, default);
        Assert.Equal(1, server.Hits);
    }

    [Fact]
    public void Http_reads_can_be_declared_in_vetoable_json() =>
        Assert.Equal(["rates.example.com"], VetoableJson.Parse("""{ "httpRead": ["rates.example.com"] }""").HttpRead);
}
