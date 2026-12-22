using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Vetoable.Sandbox.Tests;

/// <summary>Design v2's main story, screen by screen, through the same calls the SPA makes. Only Nora approves.</summary>
public sealed class TourTests : IAsyncLifetime
{
    private SandboxHost _host = null!;
    public Task InitializeAsync() { _host = new SandboxHost(); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task The_first_state_is_the_seeded_shop_in_dollars()
    {
        var visitor = await _host.SessionAsync();
        var state = await SandboxHost.StateAsync(visitor);
        Assert.Equal("USD", state.GetProperty("currency").GetString());
        Assert.False(string.IsNullOrEmpty(state.GetProperty("cellId").GetString()));
        var orders = state.GetProperty("orders").EnumerateArray().ToDictionary(o => o.GetProperty("id").GetInt32());
        Assert.Equal(("Bon app'", 2, 612.30m, 0m, "Shipped"), (orders[10249].GetProperty("customer").GetString(), orders[10249].GetProperty("customerId").GetInt32(),
            orders[10249].GetProperty("total").GetDecimal(), orders[10249].GetProperty("refunded").GetDecimal(), orders[10249].GetProperty("status").GetString()));
        Assert.Equal(1284.60m, orders[10248].GetProperty("total").GetDecimal());
        Assert.Equal(["Priya Raman", "Nora Lind", "Marcus Bell"], state.GetProperty("people").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        Assert.Empty(state.GetProperty("changesets").EnumerateArray());
    }

    [Fact]
    public async Task The_order_page_has_its_lines_and_the_total_is_their_sum()
    {
        var visitor = await _host.SessionAsync();
        var order = await SandboxHost.GetAsync(visitor, "/sandbox/orders/10249");
        var lines = order.GetProperty("lines").EnumerateArray().Select(l => (l.GetProperty("product").GetString(), l.GetProperty("quantity").GetInt32(), l.GetProperty("amount").GetDecimal())).ToList();
        Assert.Equal([("Ceramic vase, blue", 1, 49.90m), ("Linen napkins", 12, 86.40m), ("Wine glasses", 6, 476.00m)], lines);
        Assert.Equal(lines.Sum(l => l.Item3), order.GetProperty("total").GetDecimal());
        Assert.Equal("Laurence Lebihan", order.GetProperty("contact").GetString());
        for (var id = 10248; id < 10254; id++)
        {
            var o = await SandboxHost.GetAsync(visitor, $"/sandbox/orders/{id}");
            Assert.Equal(o.GetProperty("lines").EnumerateArray().Sum(l => l.GetProperty("amount").GetDecimal()), o.GetProperty("total").GetDecimal());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync("/sandbox/orders/1")).StatusCode);
    }

    [Fact]
    public async Task Complaint_the_assistants_work_Priya_alone_approves_email_reply_and_an_intact_history()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ChatProposedAsync(visitor);
        var complaint = (await SandboxHost.StateAsync(visitor)).GetProperty("complaints")[0].GetProperty("id").GetInt32();

        // Screen 2: the assistant's work - the library's run log, as Priya's <vetoable-agent-runs> reads it.
        var priya = await _host.WindowAsync(visitor, "priya");
        var runs = (await SandboxHost.GetAsync(priya, "/vetoable/agents/runs")).GetProperty("items").EnumerateArray().ToList();
        var run = await SandboxHost.GetAsync(priya, $"/vetoable/agents/runs/{Uri.EscapeDataString(Assert.Single(runs).GetProperty("id").GetString()!)}");
        var raw = run.GetRawText();
        foreach (var tool in new[] { "describe_entity", "get", "refunds_issue" }) Assert.Contains(tool, raw);
        Assert.Contains("***", raw); // the customer's email, masked, as the assistant got it
        Assert.DoesNotContain("laurence.lebihan@", raw);
        // The customer's own chat (the shop's) still carries the assistant's answer, word for word.
        var steps = SandboxHost.Steps(await SandboxHost.StateAsync(visitor), complaint.ToString()).ToList();
        Assert.Equal("I'm sorry! I can't refund it myself — I've asked someone at the shop to approve $49.90. You'll get an email.",
            steps.Last(f => f.GetProperty("step").GetString() == "reply").GetProperty("text").GetString());

        // Screen 3: Nora's approval card.
        var card = SandboxHost.Card(await SandboxHost.StateAsync(visitor), id);
        Assert.Equal(("Refund $49.90 · order 10249", "waiting", 1, "Refunds up to $500 need one approval."),
            (card.GetProperty("title").GetString(), card.GetProperty("status").GetString(), card.GetProperty("required").GetInt32(), card.GetProperty("whyYou").GetString()));
        Assert.Equal(("priya", "Northwind Assistant for Priya Raman", true), (card.GetProperty("author").GetProperty("id").GetString(),
            card.GetProperty("author").GetProperty("name").GetString(), card.GetProperty("author").GetProperty("viaAssistant").GetBoolean()));
        Assert.Equal(10249, card.GetProperty("orderId").GetInt32());
        // The refund writes only the vase's line (QA N2), named after its product, never "Order line: 6" (QA N6).
        Assert.Equal("Ceramic vase, blue", card.GetProperty("item").GetString());
        Assert.DoesNotContain(card.GetProperty("records").EnumerateArray(), r => r.GetProperty("entity").GetString() == "Order");
        var line = card.GetProperty("records").EnumerateArray().Single(r => r.GetProperty("entity").GetString() == "OrderLine");
        Assert.Equal("Ceramic vase, blue ×1", line.GetProperty("label").GetString());
        var refunded = line.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field").GetString() == "Refunded");
        Assert.Equal(("money", 0m, 49.90m), (refunded.GetProperty("kind").GetString(), refunded.GetProperty("before").GetDecimal(), refunded.GetProperty("after").GetDecimal()));
        var refund = card.GetProperty("records").EnumerateArray().Single(r => r.GetProperty("isNew").GetBoolean());
        Assert.Equal(("Refund (new)", JsonValueKind.Null), (refund.GetProperty("label").GetString(), refund.GetProperty("key").ValueKind));
        var item = refund.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field").GetString() == "OrderLineId");
        Assert.Equal(("Item", "Ceramic vase, blue"), (item.GetProperty("label").GetString(), item.GetProperty("after").GetString()));
        var email = Assert.Single(card.GetProperty("effects").EnumerateArray());
        // The approvers (Nora, Marcus) may read the customer's email and name (Vetoable:SensitiveReaders): they see who it goes to.
        Assert.Equal(("laurence.lebihan@bon-app.example", "Laurence Lebihan"), (email.GetProperty("to").GetString(), email.GetProperty("name").GetString()));
        Assert.Contains("Dear Laurence Lebihan", email.GetProperty("preview").GetString());
        // The library's answer is per person: Priya, the author (support), reads *** where Nora reads the name.
        async Task<string> EffectFor(string who) => (await SandboxHost.Json(await visitor.SendAsync(SandboxHost.As(who, HttpMethod.Get, $"/vetoable/changesets/{id}"))))
            .GetProperty("effects")[0].GetProperty("text").GetString()!;
        Assert.Equal("Tell ***: refund of $49.90 for order 10249", await EffectFor("priya"));
        Assert.Equal("Tell laurence.lebihan@bon-app.example: refund of $49.90 for order 10249", await EffectFor("nora"));
        Assert.DoesNotContain("{{", email.GetProperty("preview").GetString());
        var can = card.GetProperty("people").EnumerateArray().ToDictionary(p => p.GetProperty("id").GetString()!, p => p.GetProperty("canApprove").GetBoolean());
        Assert.Equal(new Dictionary<string, bool> { ["priya"] = false, ["nora"] = true, ["marcus"] = true }, can);
        Assert.Empty(SandboxHost.Emails(await SandboxHost.StateAsync(visitor))); // planned, not sent

        var approved = await SandboxHost.Json(await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{id}/approve", new { })));
        Assert.Equal("Applied", approved.GetProperty("status").GetString());

        // Screen 4: the customer's order, inbox and chat.
        var state = await SandboxHost.UntilAsync(visitor, s => SandboxHost.Emails(s).Any() && SandboxHost.Steps(s, complaint.ToString()).Count(f => f.GetProperty("step").GetString() == "reply") == 2, "the email and the assistant's good news");
        Assert.Equal(49.90m, (await SandboxHost.GetAsync(visitor, "/sandbox/orders/10249")).GetProperty("refunded").GetDecimal());
        var sent = SandboxHost.Emails(state).Single();
        Assert.Equal(("laurence.lebihan@bon-app.example", "Your refund of $49.90 for order 10249"), (sent.GetProperty("to").GetString(), sent.GetProperty("subject").GetString()));
        Assert.Matches(@"refund no\. \d+\)", sent.GetProperty("body").GetString());
        Assert.Equal("Good news — your refund of $49.90 was approved and applied. It's on its way.",
            SandboxHost.Steps(state, complaint.ToString()).Last(f => f.GetProperty("step").GetString() == "reply").GetProperty("text").GetString());
        var applied = SandboxHost.Card(state, id);
        Assert.Equal("applied", applied.GetProperty("status").GetString());
        Assert.Equal(["nora"], applied.GetProperty("approvals").EnumerateArray().Select(a => a.GetProperty("by").GetString()));

        // Screen 5: the order's history and its log's check - the library's own, as Nora's windows read them.
        var nora = await _host.WindowAsync(visitor, "nora");
        // The refund writes the vase's line (refunds are per item), so the record with a history is that line.
        var vase = (await SandboxHost.GetAsync(visitor, "/sandbox/orders/10249")).GetProperty("lines").EnumerateArray()
            .Single(l => l.GetProperty("product").GetString()!.StartsWith("Ceramic vase")).GetProperty("id").GetInt32();
        var history = (await SandboxHost.GetAsync(nora, $"/vetoable/records/OrderLine/history?key={vase}")).GetProperty("items").EnumerateArray().ToList();
        var entry = Assert.Single(history);
        Assert.Equal(id, entry.GetProperty("change").GetProperty("id").GetGuid());
        var events = entry.GetProperty("audit").EnumerateArray().Select(a => a.GetProperty("event").GetString()).ToList();
        Assert.Contains("Proposed", events);
        Assert.Contains("Applied", events);
        Assert.True((await SandboxHost.GetAsync(nora, "/vetoable/audit/verify")).GetProperty("intact").GetBoolean());
    }

    [Fact]
    public async Task Sam_withdraws_and_Priya_rejects_with_a_reason_through_the_library()
    {
        var visitor = await _host.SessionAsync();
        var first = await SandboxHost.ProposedRefundAsync(visitor);
        var withdrawn = await visitor.SendAsync(SandboxHost.As("priya", HttpMethod.Post, $"/vetoable/changesets/{first}/withdraw"));
        Assert.Equal("Withdrawn", (await SandboxHost.Json(withdrawn)).GetProperty("status").GetString());

        var second = await SandboxHost.ProposedRefundAsync(visitor, 30m, 10250, "Two plates were chipped.");
        var rejected = await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{second}/reject", new { reason = "Photo of the damage, please" }));
        Assert.Equal("Rejected", (await SandboxHost.Json(rejected)).GetProperty("status").GetString());
        var state = await SandboxHost.StateAsync(visitor);
        Assert.Equal("withdrawn", SandboxHost.Card(state, first).GetProperty("status").GetString());
        var card = SandboxHost.Card(state, second);
        Assert.Equal(("rejected", "nora", "Photo of the damage, please"), (card.GetProperty("status").GetString(),
            card.GetProperty("rejectedBy").GetProperty("by").GetString(), card.GetProperty("rejectedBy").GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task Reset_gives_a_fresh_shop_and_the_old_cell_is_gone()
    {
        var visitor = await _host.SessionAsync();
        var before = (await SandboxHost.StateAsync(visitor)).GetProperty("cellId").GetString();
        await SandboxHost.ProposedRefundAsync(visitor);
        var reset = await visitor.PostAsync("/sandbox/reset", null);
        Assert.Equal(HttpStatusCode.Created, reset.StatusCode);
        var state = await SandboxHost.StateAsync(visitor);
        Assert.NotEqual(before, state.GetProperty("cellId").GetString());
        Assert.Empty(state.GetProperty("changesets").EnumerateArray());
        Assert.Empty(state.GetProperty("feed").EnumerateArray());
        Assert.Empty(state.GetProperty("history").EnumerateArray());
    }

    [Fact]
    public async Task A_complaint_is_checked_before_it_is_filed()
    {
        var visitor = await _host.SessionAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 10249, amount = 10, text = new string('x', 501) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 10249, amount = 1_000_001, text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 10249, askedRefund = 10, text = "x" })).StatusCode); // the old name works too
        var missing = await visitor.PostAsJsonAsync("/sandbox/complaints", new { orderId = 1, amount = 10, text = "x" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal("Order 1 does not exist.", (await SandboxHost.Json(missing)).GetProperty("detail").GetString());
    }
}
