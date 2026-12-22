using System.Net;
using System.Net.Http.Json;

namespace Vetoable.Sandbox.Tests;

/// <summary>
/// Reads while the assistant writes (CI flake: GET /sandbox/state answered 500 under load). The cell's in-memory SQLite uses a
/// shared cache, where a read can meet a table lock held by a dry run; reads must wait a moment, never fail.
/// </summary>
public sealed class StressTests : IAsyncLifetime
{
    private readonly SandboxHost _host = new(settings: [("Sandbox:Limits:ComplaintsPer10MinutesPerCell", "100"), ("Sandbox:Limits:WritesPerMinutePerCell", "500")]);
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Reads_never_fail_while_the_assistant_writes()
    {
        var visitor = await _host.SessionAsync();
        var texts = new[] { "The vase arrived broken.", "The linen napkins arrived damaged.", "The wine glasses arrived broken.", "What email address do you have for me?" };
        using var stop = new CancellationTokenSource();
        var failures = new List<string>();
        HttpClient? window = null;
        async Task<HttpClient> Window() => window ??= await _host.WindowAsync(visitor, "nora");
        var readers = Enumerable.Range(0, 6).Select(async r =>
        {
            // The sandbox's reads and the library's (its windows: changes, the log's check), the latter with Nora's token of
            // the cell the round started on.
            var paths = new[] { "/sandbox/state", "/sandbox/orders/10249", "/vetoable/changesets", "/vetoable/audit/verify" };
            var i = 0;
            while (!stop.IsCancellationRequested)
            {
                var path = paths[(r + i++) % paths.Length];
                var res = path.StartsWith("/vetoable", StringComparison.Ordinal) ? await (await Window()).GetAsync(path) : await visitor.GetAsync(path);
                // 410 is a right answer here: a read sent with the old cookie just as the reset ended that cell.
                if (res.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Gone or HttpStatusCode.Unauthorized)) lock (failures) failures.Add($"{res.RequestMessage!.RequestUri!.AbsolutePath}: {(int)res.StatusCode}");
            }
        }).ToList();
        for (var round = 0; round < 3; round++)
        {
            // Every message is answered: a chat that met a lock must not fail (CI: one answered 500, so its reply never came).
            var answers = await Task.WhenAll(texts.Select(t => visitor.PostAsJsonAsync("/sandbox/chat", new { orderId = 10249, text = t })));
            foreach (var a in answers) Assert.True(a.IsSuccessStatusCode, $"chat in round {round}: {(int)a.StatusCode} {await a.Content.ReadAsStringAsync()}");
            await SandboxHost.UntilAsync(visitor, s => s.GetProperty("feed").EnumerateArray().Count(f => f.GetProperty("step").ValueKind == System.Text.Json.JsonValueKind.String
                && f.GetProperty("step").GetString() == "reply") >= texts.Length, "the replies"); // each round starts on a fresh cell
            await visitor.PostAsync("/sandbox/reset", null);
            window = null; // the new cell has new tokens
        }
        await stop.CancelAsync();
        await Task.WhenAll(readers);
        Assert.Empty(failures);
    }
}
