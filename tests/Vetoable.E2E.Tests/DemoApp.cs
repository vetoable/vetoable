using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Playwright;

namespace Vetoable.E2E.Tests;

/// <summary>NorthwindOps as a real process on a free port, its own SQLite file, and one Chromium for the class.</summary>
public sealed class DemoApp : IAsyncLifetime
{
    private Process? _app;
    private IPlaywright? _pw;
    public IBrowser Browser { get; private set; } = null!;
    public string Url { get; private set; } = "";
    public string DbFile { get; } = Path.Combine(Path.GetTempPath(), $"ops-e2e-{Guid.NewGuid():N}.db");
    public readonly HttpClient Http = new();

    public async Task InitializeAsync()
    {
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        // The same configuration as the tests themselves (Debug locally, Release in CI).
        var configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
        var dll = Path.Combine(repo, "samples", "NorthwindOps", "bin", configuration, "net10.0", "NorthwindOps.dll");
        if (!File.Exists(dll)) throw new FileNotFoundException("Build the demo first.", dll);
        var port = FreePort();
        Url = $"http://127.0.0.1:{port}";
        var psi = new ProcessStartInfo("dotnet", [dll]) { WorkingDirectory = Path.GetDirectoryName(dll)!, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["ASPNETCORE_URLS"] = Url;
        psi.Environment["ConnectionStrings__ops"] = $"Data Source={DbFile}";
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        _app = Process.Start(psi)!;
        _app.BeginOutputReadLine();
        _app.BeginErrorReadLine();
        for (var i = 0; i < 120; i++)
        {
            try { if ((await Http.GetAsync(Url + "/approvals")).StatusCode == HttpStatusCode.OK) break; } catch (HttpRequestException) { }
            await Task.Delay(250);
        }
        _pw = await Playwright.CreateAsync();
        Browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    public async Task DisposeAsync()
    {
        await Browser.DisposeAsync();
        _pw?.Dispose();
        if (_app is { HasExited: false }) { _app.Kill(true); await _app.WaitForExitAsync(); }
        Http.Dispose();
        foreach (var f in new[] { DbFile, DbFile + "-wal", DbFile + "-shm" }) try { File.Delete(f); } catch (IOException) { }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>Priya (or anyone) says something to the agent; returns the proposed ChangeSet id.</summary>
    public async Task<Guid> Ask(string user, string text)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Url + "/chat") { Content = JsonContent.Create(new { text }) };
        req.Headers.Add("X-Demo-User", user);
        var steps = await (await Http.SendAsync(req)).Content.ReadFromJsonAsync<List<JsonElement>>();
        return steps!.First(s => s.TryGetProperty("changeSetId", out var id) && id.ValueKind == JsonValueKind.String).GetProperty("changeSetId").GetGuid();
    }

    public async Task<string> Status(Guid id)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{Url}/vetoable/changesets/{id}");
        req.Headers.Add("X-Demo-User", "nora");
        return JsonDocument.Parse(await (await Http.SendAsync(req)).Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString()!;
    }

    /// <summary>The approvals page as a person, once Blazor is interactive.</summary>
    public async Task<IPage> Approvals(string user)
    {
        var page = await Browser.NewPageAsync();
        await page.GotoAsync($"{Url}/approvals?as={user}");
        await page.WaitForFunctionAsync("() => window.Blazor !== undefined");
        await page.WaitForTimeoutAsync(700); // the circuit connects after the prerendered page
        return page;
    }
}
