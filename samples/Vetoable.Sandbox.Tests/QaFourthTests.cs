using System.Net.Http.Json;
using System.Text.Json;

namespace Vetoable.Sandbox.Tests;

/// <summary>Server side of the fourth QA pass (the fourth pass): each test reproduces the bug it guards.</summary>
public sealed class QaFourthTests : IAsyncLifetime
{
    private readonly SandboxHost _host = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static async Task<JsonElement> ChatAsync(HttpClient tab, string text) =>
        await SandboxHost.Json(await tab.PostAsJsonAsync("/sandbox/chat", new { orderId = 10249, text }));

    /// <summary>F1a: the same message from many tabs at once files one complaint and one refund; the rest hear "already".</summary>
    [Fact]
    public async Task F1_parallel_identical_chats_file_exactly_one_complaint_and_one_proposal()
    {
        var browser = await _host.SessionAsync(); // one cookie jar: the tabs of one browser
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ChatAsync(browser, "The vase arrived broken. I want my money back.")));
        Assert.Single(answers, a => a.GetProperty("understood").GetBoolean());
        Assert.All(answers.Where(a => !a.GetProperty("understood").GetBoolean()), a => Assert.Contains("no need for another", a.GetProperty("reply").GetString()));
        var state = await SandboxHost.UntilAsync(browser, s => s.GetProperty("changesets").GetArrayLength() > 0, "the proposal");
        await Task.Delay(500);
        state = await SandboxHost.StateAsync(browser);
        Assert.Equal(1, state.GetProperty("complaints").GetArrayLength());
        Assert.Equal(1, state.GetProperty("changesets").GetArrayLength());
    }

    /// <summary>F1b: Replay pressed in two tabs at once: one new sandbox for both, and only one of them types the message.</summary>
    [Fact]
    public async Task F1_two_replays_at_once_give_one_new_sandbox_and_one_typer()
    {
        var browser = await _host.SessionAsync();
        var before = (await SandboxHost.StateAsync(browser)).GetProperty("cellId").GetString();
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ => await SandboxHost.Json(await browser.PostAsJsonAsync("/sandbox/reset", new { replay = true }))));
        Assert.Equal(both[0].GetProperty("cellId").GetString(), both[1].GetProperty("cellId").GetString());
        Assert.NotEqual(before, both[0].GetProperty("cellId").GetString());
        Assert.Equal(1, both.Count(b => b.GetProperty("typer").GetBoolean()));
        Assert.Equal(both[0].GetProperty("cellId").GetString(), (await SandboxHost.StateAsync(browser)).GetProperty("cellId").GetString());
    }

    /// <summary>F2: every sandbox answer names the cell it came from, so a tab can see it is looking at an old one.</summary>
    [Fact]
    public async Task F2_every_sandbox_answer_names_its_cell()
    {
        var browser = await _host.SessionAsync();
        var res = await browser.GetAsync("/sandbox/state");
        var cell = (await SandboxHost.Json(res)).GetProperty("cellId").GetString();
        Assert.Equal(cell, res.Headers.GetValues("X-Sandbox-Cell").Single());
    }

    /// <summary>F3: after a partial refund, an amount above what is left is answered with what is left.</summary>
    [Fact]
    public async Task F3_more_than_is_left_of_an_item_offers_the_rest()
    {
        var browser = await _host.SessionAsync();
        var fifty = await SandboxHost.ChatProposedAsync(browser, "One wine glass was cracked, please refund $50 for the wine glasses");
        await browser.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{fifty}/approve", new { }));
        await SandboxHost.UntilAsync(browser, s => SandboxHost.Card(s, fifty).GetProperty("status").GetString() == "applied", "applied");
        var answer = await ChatAsync(browser, "refund $500 for the wine glasses");
        Assert.Equal("$50.00 of $476.00 was already refunded for the glasses; I can ask for up to $426.00 more.", answer.GetProperty("reply").GetString());
        Assert.Equal(["Refund $426.00 for the glasses."], answer.GetProperty("suggestions").EnumerateArray().Select(x => x.GetString()));
    }

    /// <summary>F4: the computed status is labelled in a store manager's words.</summary>
    [Fact]
    public async Task F4_the_status_record_says_status_after_this_refund()
    {
        var browser = await _host.SessionAsync();
        var id = await SandboxHost.ChatProposedAsync(browser, "The vase arrived broken.");
        var record = SandboxHost.Card(await SandboxHost.StateAsync(browser), id).GetProperty("records").EnumerateArray()
            .Single(r => r.GetProperty("entity").GetString() == "Order status");
        Assert.Equal("Order 10249 — status after this refund", record.GetProperty("label").GetString());
    }
}
