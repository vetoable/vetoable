using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NorthwindOps;

namespace Vetoable.Sandbox.Tests;

/// <summary>The shop chat: read before anything is filed, and never a second refund for the same thing.</summary>
public sealed class ChatTests : IAsyncLifetime
{
    private readonly SandboxHost _host = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static async Task<JsonElement> ChatAsync(HttpClient http, string text, int order = 10249)
    {
        var res = await http.PostAsJsonAsync("/sandbox/chat", new { orderId = order, text });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await SandboxHost.Json(res);
    }

    private static int Complaints(JsonElement state) => state.GetProperty("complaints").GetArrayLength();

    [Fact]
    public async Task A_message_in_another_language_files_nothing_and_says_the_demo_speaks_English()
    {
        var visitor = await _host.SessionAsync();
        var answer = await ChatAsync(visitor, "верните деньги");
        Assert.False(answer.GetProperty("understood").GetBoolean());
        Assert.Equal(ChatScript.NotEnglishReply, answer.GetProperty("reply").GetString());
        Assert.Equal(["The vase arrived broken.", "The napkins arrived broken.", "What email address do you have for me?"],
            answer.GetProperty("suggestions").EnumerateArray().Select(s => s.GetString()));
        var state = await SandboxHost.StateAsync(visitor);
        Assert.Equal(0, Complaints(state));
        Assert.Empty(state.GetProperty("changesets").EnumerateArray());
    }

    [Fact]
    public async Task A_message_the_script_does_not_understand_files_nothing_and_is_answered_honestly()
    {
        var visitor = await _host.SessionAsync();
        var answer = await ChatAsync(visitor, "give me my money");
        Assert.False(answer.GetProperty("understood").GetBoolean());
        Assert.Equal(ChatScript.NotUnderstoodReply, answer.GetProperty("reply").GetString());
        Assert.Equal(0, Complaints(await SandboxHost.StateAsync(visitor)));
    }

    [Fact]
    public async Task An_understood_message_is_filed_with_the_amount_of_the_line_it_names()
    {
        var visitor = await _host.SessionAsync();
        var answer = await ChatAsync(visitor, "My wine glass broke");
        Assert.True(answer.GetProperty("understood").GetBoolean());
        Assert.Equal(476.00m, answer.GetProperty("asked").GetDecimal());
        var state = await SandboxHost.StateAsync(visitor);
        Assert.Equal(476.00m, state.GetProperty("complaints")[0].GetProperty("askedRefund").GetDecimal());
    }

    private static async Task<JsonElement> ReplyOfAsync(HttpClient http, string complaintId) =>
        SandboxHost.Steps(await SandboxHost.UntilAsync(http, s => SandboxHost.Steps(s, complaintId).Any(f => f.GetProperty("step").GetString() == "reply"), "the reply"), complaintId)
            .Last(f => f.GetProperty("step").GetString() == "reply");

    private static async Task<Guid> ChatProposalAsync(HttpClient http, string text)
    {
        var a = await ChatAsync(http, text);
        Assert.True(a.GetProperty("understood").GetBoolean(), a.ToString());
        var c = a.GetProperty("complaintId").GetInt32().ToString();
        var state = await SandboxHost.UntilAsync(http, s => SandboxHost.Steps(s, c).Any(f => f.GetProperty("step").GetString() == "proposed"), "the proposal");
        return Guid.Parse(SandboxHost.Steps(state, c).First(f => f.GetProperty("step").GetString() == "proposed").GetProperty("changesetId").GetString()!);
    }

    [Fact]
    public async Task A_second_complaint_about_the_same_item_is_never_proposed_waiting_or_applied()
    {
        var visitor = await _host.SessionAsync();
        var first = await ChatProposalAsync(visitor, "The vase arrived broken. I want my money back.");

        // The same vase again while the first waits: Vetoable's store says so; nothing is filed.
        var waiting = await ChatAsync(visitor, "The vase arrived broken. Refund it.");
        Assert.False(waiting.GetProperty("understood").GetBoolean());
        Assert.Equal("A refund of $49.90 for the vase is already waiting for approval — no need for another.", waiting.GetProperty("reply").GetString());
        Assert.Equal(1, Complaints(await SandboxHost.StateAsync(visitor)));

        // Applied: the chat says it is refunded.
        (await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{first}/approve"))).EnsureSuccessStatusCode();
        await SandboxHost.UntilAsync(visitor, s => SandboxHost.Card(s, first).GetProperty("status").GetString() == "applied", "applied");
        Assert.Equal("The vase is already fully refunded — no need for another.", (await ChatAsync(visitor, "my vase is broken")).GetProperty("reply").GetString());

        // Past the chat (a complaint naming the item, e.g. a real model's own call): the shop's one-refund-per-item rule
        // refuses it in the dry run, the assistant passes that on, and no new proposal exists.
        var vase = (await SandboxHost.GetAsync(visitor, "/sandbox/orders/10249")).GetProperty("lines").EnumerateArray()
            .Single(l => l.GetProperty("product").GetString()!.StartsWith("Ceramic vase")).GetProperty("id").GetInt32();
        var res = await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 10249, amount = 10m, text = "The vase arrived broken.", orderLineId = vase });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var direct = (await SandboxHost.Json(res)).GetProperty("complaintId").GetInt32().ToString();
        var reply = await ReplyOfAsync(visitor, direct);
        Assert.Equal("The Ceramic vase, blue on order 10249 is already fully refunded: no need for another.", reply.GetProperty("text").GetString());
        var state = await SandboxHost.StateAsync(visitor);
        Assert.DoesNotContain(SandboxHost.Steps(state, direct), f => f.GetProperty("step").GetString() == "proposed");
        Assert.Single(state.GetProperty("changesets").EnumerateArray());

        // Another item of the same order is still fine.
        Assert.True((await ChatAsync(visitor, "The linen napkins arrived damaged.")).GetProperty("understood").GetBoolean());
    }

    [Fact]
    public async Task A_contact_question_files_no_amount_and_the_assistant_answers_without_proposing()
    {
        var visitor = await _host.SessionAsync();
        var answer = await ChatAsync(visitor, "What email address do you have for me?");
        Assert.True(answer.GetProperty("understood").GetBoolean());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("asked").ValueKind);
        var complaint = answer.GetProperty("complaintId").GetInt32().ToString();
        var reply = await ReplyOfAsync(visitor, complaint);
        Assert.StartsWith("I'm sorry, I can't see contact details", reply.GetProperty("text").GetString());
        var state = await SandboxHost.StateAsync(visitor);
        Assert.Equal(0m, state.GetProperty("complaints")[0].GetProperty("askedRefund").GetDecimal());
        Assert.Empty(state.GetProperty("changesets").EnumerateArray());
        Assert.Contains(state.GetProperty("history").EnumerateArray(), h => h.GetProperty("text").GetString() == "Customer asked about order 10249: \"What email address do you have for me?\"");
    }

    [Fact]
    public async Task With_two_amounts_the_named_item_wins_and_without_one_the_assistant_asks_which()
    {
        var visitor = await _host.SessionAsync();
        var named = await ChatAsync(visitor, "I paid $612.30 but only the $49.90 vase broke");
        Assert.Equal(49.90m, named.GetProperty("asked").GetDecimal());
        await SandboxHost.UntilAsync(visitor, s => s.GetProperty("changesets").GetArrayLength() > 0, "the vase's refund waiting");
        var which = await ChatAsync(visitor, "Refund $20 or $30 please");
        Assert.False(which.GetProperty("understood").GetBoolean());
        Assert.Equal(ChatScript.AskAmountReply, which.GetProperty("reply").GetString());
        // The vase is waiting now (QA N7): only the items still open are offered.
        Assert.Equal(["The napkins arrived broken.", "The glasses arrived broken."], which.GetProperty("suggestions").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(1, Complaints(await SandboxHost.StateAsync(visitor)));
    }

    [Fact]
    public async Task Two_refunds_for_one_item_past_the_chat_the_second_fails_at_apply_in_plain_words()
    {
        var visitor = await _host.SessionAsync();
        // The chat lets only one through (QA F1); a caller past it (a real model's own call) can still propose twice.
        var vase = (await SandboxHost.GetAsync(visitor, "/sandbox/orders/10249")).GetProperty("lines").EnumerateArray()
            .Single(l => l.GetProperty("product").GetString()!.StartsWith("Ceramic vase")).GetProperty("id").GetInt32();
        var ids = new List<Guid>();
        foreach (var text in new[] { "The vase arrived broken.", "The vase arrived broken!" })
        {
            var res = await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 10249, amount = 49.90m, text, orderLineId = vase });
            var c = (await SandboxHost.Json(res)).GetProperty("complaintId").GetInt32().ToString();
            var st = await SandboxHost.UntilAsync(visitor, s => SandboxHost.Steps(s, c).Any(f => f.GetProperty("step").GetString() == "proposed"), "the proposal");
            ids.Add(Guid.Parse(SandboxHost.Steps(st, c).First(f => f.GetProperty("step").GetString() == "proposed").GetProperty("changesetId").GetString()!));
        }
        (await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{ids[0]}/approve"))).EnsureSuccessStatusCode();
        await SandboxHost.UntilAsync(visitor, s => SandboxHost.Card(s, ids[0]).GetProperty("status").GetString() == "applied", "first applied");
        // The second is approved too: at apply the shop's rule finds the first refund, so nothing is paid twice.
        var second = await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{ids[1]}/approve"));
        var state = await SandboxHost.UntilAsync(visitor, s => SandboxHost.Card(s, ids[1]).GetProperty("status").GetString() is not "waiting" and not "approved", "the second decided");
        var card = SandboxHost.Card(state, ids[1]);
        Assert.Equal("failed", card.GetProperty("status").GetString());
        Assert.Contains("already fully refunded", card.GetProperty("reason").GetString());
        Assert.DoesNotContain("ChangeSet", card.GetProperty("reason").GetString());
        Assert.Equal(49.90m, (await SandboxHost.GetAsync(visitor, "/sandbox/orders/10249")).GetProperty("refunded").GetDecimal());
        _ = second;
    }
}
