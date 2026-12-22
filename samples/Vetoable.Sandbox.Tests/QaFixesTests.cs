using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Vetoable.Sandbox.Tests;

/// <summary>Server side of the QA report (design/sandbox-qa.md): each test reproduces the bug it guards.</summary>
public sealed class QaFixesTests : IAsyncLifetime
{
    private readonly SandboxHost _host = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task B1_api_answers_are_never_cached_errors_included()
    {
        var nobody = _host.Visitor();
        var res = await nobody.GetAsync("/sandbox/state"); // 401
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.True(res.Headers.CacheControl?.NoStore);
        var visitor = await _host.SessionAsync();
        Assert.True((await visitor.GetAsync("/sandbox/state")).Headers.CacheControl?.NoStore);
        Assert.True((await visitor.GetAsync($"/vetoable/changesets/{Guid.NewGuid()}")).Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task B1_reset_answers_with_the_new_cookie_and_that_tab_reads_the_fresh_shop_at_once()
    {
        var visitor = await _host.SessionAsync();
        await SandboxHost.ProposedRefundAsync(visitor);
        await using var sse = await SseReader.OpenAsync(visitor);
        var reset = await visitor.PostAsync("/sandbox/reset", null);
        Assert.Equal(HttpStatusCode.Created, reset.StatusCode);
        // The very next read (the client's, after the old stream says "reset") uses the new cookie: 200 and an empty shop.
        var state = await SandboxHost.StateAsync(visitor);
        Assert.Empty(state.GetProperty("changesets").EnumerateArray());
        Assert.Contains("\"reset\"", (await sse.UntilAsync(f => f.Event == "cell")).Last().Data);
    }

    [Fact]
    public async Task B4_a_waiting_card_shows_the_value_now_when_the_data_moved_after_the_proposal()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor, 86.40m, text: "The linen napkins arrived damaged.");
        Refunded(SandboxHost.Card(await SandboxHost.StateAsync(visitor), id), out var before, out var now);
        Assert.Equal((0m, (decimal?)null), (before, now)); // nothing moved yet
        (await visitor.PostAsJsonAsync("/sandbox/meanwhile", new { orderId = 10249, amount = 20m })).EnsureSuccessStatusCode();
        Refunded(SandboxHost.Card(await SandboxHost.StateAsync(visitor), id), out before, out now);
        Assert.Equal((0m, (decimal?)20m), (before, now)); // as proposed, and what it is now
    }

    [Fact]
    public async Task m3_stale_says_in_plain_words_that_the_data_changed_after_the_proposal()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor, 86.40m, text: "The linen napkins arrived damaged.");
        (await visitor.PostAsJsonAsync("/sandbox/meanwhile", new { orderId = 10249, amount = 20m })).EnsureSuccessStatusCode();
        await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{id}/approve"));
        var card = SandboxHost.Card(await SandboxHost.UntilAsync(visitor, s => SandboxHost.Card(s, id).GetProperty("status").GetString() == "stale", "stale"), id);
        Assert.Equal("The data changed after this was proposed, so nothing was applied. Propose it again if it is still needed.", card.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task M7_after_stale_the_assistant_promises_nothing_it_will_not_do()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor, 86.40m, text: "The linen napkins arrived damaged.");
        (await visitor.PostAsJsonAsync("/sandbox/meanwhile", new { orderId = 10249, amount = 20m })).EnsureSuccessStatusCode();
        await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{id}/approve"));
        var state = await SandboxHost.UntilAsync(visitor, s => s.GetProperty("feed").EnumerateArray().Any(f => (f.GetProperty("text").GetString() ?? "").StartsWith("Update: the order changed")), "the update");
        var update = state.GetProperty("feed").EnumerateArray().Last(f => (f.GetProperty("text").GetString() ?? "").StartsWith("Update:")).GetProperty("text").GetString()!;
        Assert.DoesNotContain("I'll look at it again", update);
        Assert.Contains("write to us again", update);
    }

    private static void Refunded(JsonElement card, out decimal before, out decimal? now)
    {
        var field = card.GetProperty("records").EnumerateArray().Single(r => r.GetProperty("entity").GetString() == "Order")
            .GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field").GetString() == "RefundedOnOrder");
        before = field.GetProperty("before").GetDecimal();
        now = field.TryGetProperty("now", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetDecimal() : null;
    }
}
