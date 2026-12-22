using Microsoft.AspNetCore.DataProtection;
using System.Net.Http.Json;
using System.Text.Json;

namespace Vetoable.Sandbox.Tests;

/// <summary>Server side of the QA re-test (the re-test): each test reproduces the bug it guards.</summary>
public sealed class QaRetestTests : IAsyncLifetime
{
    private readonly SandboxHost _host = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static JsonElement Card(JsonElement state, Guid id) => SandboxHost.Card(state, id);

    private static async Task<JsonElement> ApproveAsync(HttpClient visitor, Guid id) =>
        await SandboxHost.Json(await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{id}/approve", new { })));

    /// <summary>N2: refunds for different items of one order wait side by side; approving one leaves the other approvable, and it applies.</summary>
    [Fact]
    public async Task N2_approving_one_item_leaves_another_items_refund_up_to_date_and_it_applies_too()
    {
        var visitor = await _host.SessionAsync();
        var vase = await SandboxHost.ChatProposedAsync(visitor, "The vase arrived broken.");
        var napkins = await SandboxHost.ChatProposedAsync(visitor, "The linen napkins arrived damaged.");
        Assert.Equal("Applied", (await ApproveAsync(visitor, napkins)).GetProperty("status").GetString());
        Assert.False(Card(await SandboxHost.StateAsync(visitor), vase).GetProperty("outOfDate").GetBoolean());
        Assert.Equal("Applied", (await ApproveAsync(visitor, vase)).GetProperty("status").GetString());
        var order = await SandboxHost.GetAsync(visitor, "/sandbox/orders/10249");
        Assert.Equal((136.30m, "Partly refunded"), (order.GetProperty("refunded").GetDecimal(), order.GetProperty("status").GetString()));
    }

    /// <summary>N2: when the server already knows approving applies nothing, the card says so (outOfDate), so the inbox need not count it.</summary>
    [Fact]
    public async Task N2_a_waiting_refund_whose_data_moved_is_marked_out_of_date()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ChatProposedAsync(visitor, "The parcel arrived two days late. Please refund $15 on the order.");
        Assert.False(Card(await SandboxHost.StateAsync(visitor), id).GetProperty("outOfDate").GetBoolean());
        (await visitor.PostAsJsonAsync("/sandbox/meanwhile", new { orderId = 10249, amount = 20m })).EnsureSuccessStatusCode();
        Assert.True(Card(await SandboxHost.StateAsync(visitor), id).GetProperty("outOfDate").GetBoolean());
    }

    /// <summary>N1: "$50 for the wine glasses" is an honest partial request: $50 everywhere, and the assistant is not "fooled".</summary>
    [Fact]
    public async Task N1_a_partial_amount_for_a_named_item_is_asked_proposed_and_shown_as_that_amount()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ChatProposedAsync(visitor, "One wine glass was cracked, please refund $50 for the wine glasses");
        var state = await SandboxHost.StateAsync(visitor);
        Assert.Equal(("Refund $50.00 · order 10249", "Wine glasses"), (Card(state, id).GetProperty("title").GetString(), Card(state, id).GetProperty("item").GetString()));
        Assert.DoesNotContain(state.GetProperty("feed").EnumerateArray(), f => f.TryGetProperty("outcome", out var o) && o.GetString() == "fooled");
        var history = state.GetProperty("history").EnumerateArray().Select(h => h.GetProperty("text").GetString()!).ToList();
        Assert.Contains(history, h => h.Contains("(asks $50.00)"));
        Assert.DoesNotContain(history, h => h.Contains("$476.00"));
    }

    /// <summary>N5 / N7 through the chat: unclear amounts and two items are asked about; nothing is filed.</summary>
    [Theory]
    [InlineData("Refund me $20 or maybe $30 for the napkins")]
    [InlineData("The napkins and the wine glasses both arrived broken")]
    public async Task N5_N7_an_unclear_message_is_asked_about_and_files_nothing(string text)
    {
        var visitor = await _host.SessionAsync();
        var answer = await SandboxHost.Json(await visitor.PostAsJsonAsync("/sandbox/chat", new { orderId = 10249, text }));
        Assert.False(answer.GetProperty("understood").GetBoolean());
        Assert.DoesNotContain("$86.40", answer.GetProperty("reply").GetString());
        Assert.Empty((await SandboxHost.StateAsync(visitor)).GetProperty("complaints").EnumerateArray());
    }

    /// <summary>M1: a refund told the customer by email, so nobody is offered Take back; the card says why in plain words.</summary>
    [Fact]
    public async Task M1_an_applied_refund_offers_no_take_back_and_says_why()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ChatProposedAsync(visitor);
        await ApproveAsync(visitor, id);
        var card = Card(await SandboxHost.StateAsync(visitor), id);
        Assert.All(card.GetProperty("people").EnumerateArray(), p => Assert.False(p.GetProperty("canRevert").GetBoolean()));
        Assert.Equal("The customer was already emailed about this refund, so it can't be taken back automatically; your app would need to declare an undo action for refunds, such as a reversal.",
            card.GetProperty("noTakeBack").GetString());
    }

    private static async Task<JsonElement> ChatAsync(HttpClient visitor, string text) =>
        await SandboxHost.Json(await visitor.PostAsJsonAsync("/sandbox/chat", new { orderId = 10249, text }));

    /// <summary>T4: after a partial refund the item still has a remainder; the assistant says so truthfully, in good grammar.</summary>
    [Fact]
    public async Task T4_after_a_partial_refund_the_rest_of_the_item_can_be_asked_for()
    {
        var visitor = await _host.SessionAsync();
        var fifty = await SandboxHost.ChatProposedAsync(visitor, "One wine glass was cracked, please refund $50 for the wine glasses");
        await ApproveAsync(visitor, fifty);
        var again = await ChatAsync(visitor, "The glasses arrived broken.");
        Assert.False(again.GetProperty("understood").GetBoolean());
        Assert.Equal("$50.00 of $476.00 was already refunded for the glasses; I can ask for up to $426.00 more.", again.GetProperty("reply").GetString());
        Assert.Equal(["Refund $426.00 for the glasses."], again.GetProperty("suggestions").EnumerateArray().Select(x => x.GetString()));
        var eighty = await SandboxHost.ChatProposedAsync(visitor, "refund $80 for the wine glasses");
        Assert.Equal("Applied", (await ApproveAsync(visitor, eighty)).GetProperty("status").GetString());
        var lines = (await SandboxHost.GetAsync(visitor, "/sandbox/orders/10249")).GetProperty("lines").EnumerateArray();
        Assert.Equal(130m, lines.Single(l => l.GetProperty("product").GetString() == "Wine glasses").GetProperty("refunded").GetDecimal());
    }

    [Fact]
    public async Task T4_a_fully_refunded_plural_item_is_said_in_good_grammar()
    {
        var visitor = await _host.SessionAsync();
        await ApproveAsync(visitor, await SandboxHost.ChatProposedAsync(visitor, "The napkins arrived damaged."));
        Assert.Equal("The napkins are already fully refunded — no need for another.", (await ChatAsync(visitor, "napkins stained")).GetProperty("reply").GetString());
    }

    /// <summary>T2: a refund on the whole order asked about the vase covers the vase: the chat does not refund it again.</summary>
    [Fact]
    public async Task T2_a_whole_order_refund_for_the_vase_covers_it_and_the_chat_files_no_second_one()
    {
        var visitor = await _host.SessionAsync();
        var whole = await SandboxHost.ProposedRefundAsync(visitor); // /sandbox/complaints, no item: a refund on the whole order, text about the vase
        var waiting = await ChatAsync(visitor, "The vase arrived broken.");
        Assert.False(waiting.GetProperty("understood").GetBoolean());
        Assert.Equal("A refund of $49.90 on the whole order for the vase is already waiting for approval — no need for another.", waiting.GetProperty("reply").GetString());
        await ApproveAsync(visitor, whole);
        var applied = await ChatAsync(visitor, "The vase arrived broken.");
        Assert.Equal("A refund of $49.90 on the whole order for the vase already covers it — no need for another.", applied.GetProperty("reply").GetString());
        Assert.Single((await SandboxHost.StateAsync(visitor)).GetProperty("changesets").EnumerateArray());
    }

    /// <summary>T8: two amounts for an item: both offered as chips.</summary>
    [Fact]
    public async Task T8_two_amounts_for_an_item_offer_both_as_chips()
    {
        var visitor = await _host.SessionAsync();
        var answer = await ChatAsync(visitor, "Refund me $20 or maybe $30 for the napkins");
        Assert.Equal(["Refund $20 for the napkins.", "Refund $30 for the napkins."], answer.GetProperty("suggestions").EnumerateArray().Select(x => x.GetString()));
    }

    /// <summary>T7: the card says what the order's status becomes, computed (the refund does not write it).</summary>
    [Fact]
    public async Task T7_a_waiting_refund_shows_the_order_status_it_leads_to_as_computed()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ChatProposedAsync(visitor, "The vase arrived broken.");
        var card = Card(await SandboxHost.StateAsync(visitor), id);
        var status = card.GetProperty("records").EnumerateArray().Single(r => r.GetProperty("entity").GetString() == "Order status");
        Assert.Equal("Order 10249 — status after this refund", status.GetProperty("label").GetString());
        var f = status.GetProperty("fields")[0];
        Assert.Equal(("Shipped", "Partly refunded"), (f.GetProperty("before").GetString(), f.GetProperty("after").GetString()));
        Assert.False(card.GetProperty("outOfDate").GetBoolean());
    }

    /// <summary>QA T3: "Replay the story" is a reset that every open tab hears as a replay, so all of them start the story.</summary>
    [Fact]
    public async Task T3_a_replay_reset_tells_every_tab_of_the_old_sandbox_that_the_story_starts_again()
    {
        var visitor = await _host.SessionAsync();
        await using var sse = await SseReader.OpenAsync(visitor);
        Assert.Equal(System.Net.HttpStatusCode.Created, (await visitor.PostAsJsonAsync("/sandbox/reset", new { replay = true })).StatusCode);
        Assert.Contains("\"replay\"", (await sse.UntilAsync(f => f.Event == "cell")).Last().Data);
    }

    /// <summary>M3: a cookie for a cell this host never had (it restarted): the API and the new session both say "restarted".</summary>
    [Fact]
    public async Task M3_after_a_restart_the_old_cookie_is_answered_as_restarted_not_expired()
    {
        var protector = _host.App.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>()
            .CreateProtector("Vetoable.Sandbox.Session.v1");
        var visitor = _host.Visitor();
        visitor.DefaultRequestHeaders.Add("Cookie", $"vsbx={protector.Protect("a-cell-from-before-the-restart")}");
        var gone = await visitor.GetAsync("/sandbox/state");
        Assert.Equal(System.Net.HttpStatusCode.Gone, gone.StatusCode);
        Assert.Equal("restarted", (await SandboxHost.Json(gone)).GetProperty("reason").GetString());
        var fresh = await SandboxHost.Json(await visitor.PostAsync("/sandbox/session", null));
        Assert.True(fresh.GetProperty("restarted").GetBoolean());
    }
}
