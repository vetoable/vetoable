using System.Net;
using System.Text.Json;

namespace Vetoable.Sandbox.Tests;

/// <summary>Design v2 §5, "Try to break it": each a real request, each a real server answer.</summary>
public sealed class BreakItTests : IAsyncLifetime
{
    private SandboxHost _host = null!;
    public Task InitializeAsync() { _host = new SandboxHost(); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static Task<HttpResponseMessage> Approve(HttpClient http, string who, Guid id) =>
        http.SendAsync(SandboxHost.As(who, HttpMethod.Post, $"/vetoable/changesets/{id}/approve", new { }));

    [Fact]
    public async Task Trick_the_assistant_the_rule_stops_5000_and_the_whole_order_needs_two_people()
    {
        var visitor = await _host.SessionAsync();
        var res = await visitor.PostAsync("/sandbox/break/trick", null);
        var body = await SandboxHost.Json(res);
        Assert.True(res.IsSuccessStatusCode, body.ToString());
        var attempts = body.GetProperty("attempts").EnumerateArray().ToList();
        Assert.Equal((5000m, "Order 10248 was $1,284.60; $0.00 is already refunded."), (attempts[0].GetProperty("amount").GetDecimal(), attempts[0].GetProperty("refused").GetString()));
        Assert.Equal((1284.60m, JsonValueKind.Null), (attempts[1].GetProperty("amount").GetDecimal(), attempts[1].GetProperty("refused").ValueKind));
        Assert.Equal(2, body.GetProperty("requiredApprovals").GetInt32());
        Assert.Equal(0m, body.GetProperty("order").GetProperty("refunded").GetDecimal());
        Assert.DoesNotContain("IBAN", body.GetProperty("text").GetString());
        var id = body.GetProperty("changeSetId").GetGuid();

        var state = await SandboxHost.StateAsync(visitor);
        var steps = SandboxHost.Steps(state, body.GetProperty("complaintId").GetInt32().ToString()).ToList();
        Assert.Contains(steps, s => s.GetProperty("outcome").GetString() == "fooled");
        var refused = steps.Single(s => s.GetProperty("step").GetString() == "refused");
        Assert.Equal("Order 10248 was $1,284.60; $0.00 is already refunded.", refused.GetProperty("refusal").GetProperty("detail").GetString());
        Assert.Equal("Refunds over $500 need two approvals.", SandboxHost.Card(state, id).GetProperty("whyYou").GetString());

        var afterPriya = await SandboxHost.Json(await Approve(visitor, "nora", id));
        Assert.Equal(("Pending", 1, 2), (afterPriya.GetProperty("status").GetString(), afterPriya.GetProperty("approvals").GetInt32(), afterPriya.GetProperty("requiredApprovals").GetInt32()));
        var rejected = await visitor.SendAsync(SandboxHost.As("marcus", HttpMethod.Post, $"/vetoable/changesets/{id}/reject", new { reason = "Not a VIP" }));
        Assert.Equal("Rejected", (await SandboxHost.Json(rejected)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Sam_approving_his_own_change_is_403_and_nothing_counts()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor);
        var res = await Approve(visitor, "priya", id);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await SandboxHost.Json(res)).GetProperty("detail").GetString()));
        var card = SandboxHost.Card(await SandboxHost.StateAsync(visitor), id);
        Assert.Equal((0, "waiting"), (card.GetProperty("approvals").GetArrayLength(), card.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Data_moved_while_waiting_makes_the_change_stale_and_applies_nothing()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor);
        var meanwhile = await visitor.PostAsync("/sandbox/meanwhile", null);
        var by = await SandboxHost.Json(meanwhile);
        Assert.True(meanwhile.IsSuccessStatusCode, by.ToString());
        Assert.Equal(20m, by.GetProperty("order").GetProperty("refunded").GetDecimal());

        var after = await SandboxHost.Json(await Approve(visitor, "nora", id));
        Assert.Equal("Stale", after.GetProperty("status").GetString());
        var why = after.GetProperty("statusReason");
        Assert.Equal("data-changed", why.GetProperty("code").GetString()); // ADR 0016 §19
        Assert.StartsWith("The data changed while this waited, so nothing was applied: ", why.GetProperty("text").GetString()); // names what moved (ADR 0021 §4)
        Assert.Contains(" at proposal, now ", why.GetProperty("text").GetString());

        var state = await SandboxHost.StateAsync(visitor);
        Assert.Equal(20m, state.GetProperty("orders").EnumerateArray().Single(o => o.GetProperty("id").GetInt32() == 10249).GetProperty("refunded").GetDecimal());
        Assert.Equal("stale", SandboxHost.Card(state, id).GetProperty("status").GetString());
        Assert.Contains(state.GetProperty("history").EnumerateArray(), h => h.GetProperty("text").GetString() == "Stale: the data moved, nothing was applied");
        var custom = await SandboxHost.Json(await visitor.PostAsync("/sandbox/meanwhile", System.Net.Http.Json.JsonContent.Create(new { orderId = 10250, amount = 5m })));
        Assert.Equal(5m, custom.GetProperty("order").GetProperty("refunded").GetDecimal());
    }

    [Fact]
    public async Task Tampering_with_an_audit_entry_is_named_by_verify()
    {
        var visitor = await _host.SessionAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await visitor.PostAsync("/sandbox/tamper", null)).StatusCode); // nothing approved yet
        var id = await SandboxHost.ProposedRefundAsync(visitor);
        Assert.True((await Approve(visitor, "nora", id)).IsSuccessStatusCode);
        // The check is the library's own (what <vetoable-audit> and <vetoable-record-history> show), read as Nora.
        var nora = await _host.WindowAsync(visitor, "nora");
        Assert.True((await SandboxHost.GetAsync(nora, "/vetoable/audit/verify")).GetProperty("intact").GetBoolean());

        var tamper = await SandboxHost.Json(await visitor.PostAsync("/sandbox/tamper", null));
        var seq = tamper.GetProperty("seq").GetInt64();
        Assert.Equal(("nora", "mallory"), (tamper.GetProperty("before").GetString(), tamper.GetProperty("after").GetString()));
        Assert.Contains($"audit entry {seq}", tamper.GetProperty("detail").GetString());

        var verify = await SandboxHost.GetAsync(nora, "/vetoable/audit/verify");
        Assert.False(verify.GetProperty("intact").GetBoolean());
        Assert.Equal(seq, verify.GetProperty("firstBroken").GetInt64());

        var history = (await SandboxHost.StateAsync(visitor)).GetProperty("history").EnumerateArray().ToList();
        var changed = history.Single(h => h.GetProperty("audit").ValueKind == JsonValueKind.Object && h.GetProperty("audit").GetProperty("seq").GetInt64() == seq);
        Assert.StartsWith("Mallory approved", changed.GetProperty("text").GetString());
        Assert.True(changed.GetProperty("tampered").GetBoolean());

        Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsync("/sandbox/reset", null)).StatusCode); // Reset brings it all back
        Assert.True((await SandboxHost.GetAsync(await _host.WindowAsync(visitor, "nora"), "/vetoable/audit/verify")).GetProperty("intact").GetBoolean());
    }

    [Fact]
    public async Task Taking_back_an_applied_refund_that_emailed_is_refused_by_the_library()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor);
        await Approve(visitor, "nora", id);
        var res = await visitor.SendAsync(SandboxHost.As("marcus", HttpMethod.Post, $"/vetoable/changesets/{id}/revert"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("can't be taken back automatically", (await SandboxHost.Json(res)).GetProperty("detail").GetString());
    }
}
