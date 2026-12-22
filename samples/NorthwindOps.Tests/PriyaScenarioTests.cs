using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NorthwindOps;
using Vetoable.AspNetCore;

namespace NorthwindOps.Tests;

/// <summary>
/// Sprint 4, T9.2: Priya (support) asks the agent in chat; the agent proposes through the app's own RefundService; Nora and Marcus
/// approve in the approvals API; it is applied, the email goes out, and the agent tells Priya. Plus stale, reject and undo.
/// </summary>
public sealed class SamScenarioTests : IAsyncLifetime
{
    private readonly string _db = $"Data Source=file:ops{Guid.NewGuid():N}?mode=memory&cache=shared";
    private SqliteConnection _keepAlive = null!;
    private WebApplicationFactory<Program> _app = null!;
    private static readonly JsonSerializerOptions Web = VetoableHttpJson.Options; // the API's JSON (ADR 0015 §2)

    public Task InitializeAsync()
    {
        _keepAlive = new SqliteConnection(_db);
        _keepAlive.Open();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:ops", _db));
        _app.CreateClient().Dispose(); // start: seed
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _keepAlive.DisposeAsync();
    }

    private HttpClient As(string user)
    {
        var http = _app.CreateClient();
        http.DefaultRequestHeaders.Add("X-Demo-User", user);
        http.DefaultRequestHeaders.Add("X-Vetoable-Request", "1"); // writes without a Bearer token must say so (ADR 0015 §4)
        return http;
    }

    [Fact]
    public async Task The_demo_sign_in_is_no_Bearer_token_so_a_write_without_X_Vetoable_Request_is_refused()
    {
        var priya = _app.CreateClient();
        priya.DefaultRequestHeaders.Add("X-Demo-User", "priya");
        var res = await priya.PostAsJsonAsync("/vetoable/changesets", new { action = "credit.raise", arguments = new { customerId = 3, newLimit = 9000 } });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Contains("csrf-header-missing", await res.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, (await As("priya").PostAsJsonAsync("/vetoable/changesets", new { action = "credit.raise", arguments = new { customerId = 3, newLimit = 9000 } })).StatusCode);
    }

    private async Task<List<JsonElement>> Chat(string user, string text)
    {
        var res = await As(user).PostAsJsonAsync("/chat", new { text });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<List<JsonElement>>(Web))!;
    }

    private static Guid Proposed(List<JsonElement> steps) =>
        steps.Single(s => s.GetProperty("kind").ValueKind == JsonValueKind.Number ? s.GetProperty("kind").GetInt32() == 3 : s.GetProperty("kind").GetString() == "Proposed")
            .GetProperty("changeSetId").GetGuid();

    private async Task<PersonChangeSet> Post(string user, string path, object? body = null)
    {
        var res = await As(user).PostAsJsonAsync(path, body ?? new { });
        var raw = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{path}: {(int)res.StatusCode} {raw}");
        return JsonSerializer.Deserialize<PersonChangeSet>(raw, Web)!;
    }

    private T Db<T>(Func<OpsContext, T> read)
    {
        using var scope = _app.Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<OpsContext>());
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(100);
        Assert.True(condition(), "waited for: " + what);
    }

    [Fact]
    public async Task Sam_asks_the_agent_people_approve_the_email_goes_out_and_the_agent_tells_her()
    {
        var steps = await Chat("priya", "The customer says order 10250 arrived damaged, please refund 50 for order 10250");
        var id = Proposed(steps);
        Assert.Equal(0m, Db(db => db.Orders.Single(o => o.Id == 10250).RefundedOnOrder)); // proposed only

        Assert.Equal(HttpStatusCode.Forbidden, (await As("priya").PostAsJsonAsync($"/vetoable/changesets/{id}/approve", new { })).StatusCode);
        var shown = await _app.CreateClient().SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/vetoable/changesets/{id}") { Headers = { { "X-Demo-User", "nora" } } });
        var details = JsonSerializer.Deserialize<PersonChangeSet>(await shown.Content.ReadAsStringAsync(), Web)!;
        Assert.Contains(details.Changes, c => c.Entity == "Refund");
        Assert.Contains(details.Effects, e => e.Kind == "email" && e.Text == "Tell ***: refund of $50.00 for order 10250"); // the customer's email is a field nora may not read

        var done = await Post("nora", $"/vetoable/changesets/{id}/approve");
        if (done.Status == "Pending") done = await Post("marcus", $"/vetoable/changesets/{id}/approve");
        Assert.Equal("Applied", done.Status);
        Assert.Equal(50m, Db(db => db.Orders.Single(o => o.Id == 10250).RefundedOnOrder)); // a refund on the order as a whole

        var email = Db(db => db.Orders.Where(o => o.Id == 10250).Select(o => o.Customer!.Email).Single());
        var sent = _app.Services.GetRequiredService<LogEmails>().Sent;
        await Until(() => { lock (sent) return sent.Contains($"Tell {email}: refund of $50.00 for order 10250"); }, "the email, to the customer's address read at sending");
        await Until(() => As("priya").GetStringAsync("/chat/priya/messages").GetAwaiter().GetResult().Contains("approved and applied"), "the agent telling Priya");
    }

    [Fact]
    public async Task A_change_made_meanwhile_makes_the_proposal_stale_and_nothing_is_written()
    {
        var id = Proposed(await Chat("priya", "refund 30 for order 10251"));
        Db(db => { db.Orders.Single(o => o.Id == 10251).RefundedOnOrder = 10m; return db.SaveChanges(); }); // a clerk in the old screen
        var done = await Post("nora", $"/vetoable/changesets/{id}/approve");
        if (done.Status == "Pending") done = await Post("marcus", $"/vetoable/changesets/{id}/approve");
        Assert.Equal("Stale", done.Status);
        Assert.Equal(10m, Db(db => db.Orders.Single(o => o.Id == 10251).RefundedOnOrder));
        Assert.Equal(0, Db(db => db.Refunds.Count()));
    }

    [Fact]
    public async Task A_rejection_reaches_the_agent_without_the_reviewers_words()
    {
        var id = Proposed(await Chat("priya", "refund 40 for order 10252"));
        Assert.Equal("Rejected", (await Post("nora", $"/vetoable/changesets/{id}/reject", new { reason = "Mrs Labrune already got a voucher" })).Status);
        await Until(() => Db(_ => true) && As("priya").GetStringAsync("/chat/priya/messages").GetAwaiter().GetResult().Contains("Update"), "the agent told of the rejection");
        Assert.DoesNotContain("Labrune", await As("priya").GetStringAsync("/chat/priya/messages"));
    }

    [Fact]
    public async Task A_credit_limit_raise_is_taken_back_a_refund_that_emailed_cannot_be()
    {
        // The assistant's profile (vetoable.json) proposes refunds only: Priya proposes the credit raise herself, in the approvals API.
        var credit = (await Post("priya", "/vetoable/changesets", new { action = "credit.raise", arguments = new { customerId = 3, newLimit = 9000 } })).Id;
        await Post("nora", $"/vetoable/changesets/{credit}/approve");
        Assert.Equal("Applied", (await Post("marcus", $"/vetoable/changesets/{credit}/approve")).Status);
        Assert.Equal(9000m, Db(db => db.Customers.Single(c => c.Id == 3).CreditLimit));
        var revert = await Post("nora", $"/vetoable/changesets/{credit}/revert");
        Assert.Equal(2, revert.RequiredApprovals); // as many as the original; its author (Nora) cannot be one of them
        await Post("marcus", $"/vetoable/changesets/{revert.Id}/approve");
        Assert.Equal("Applied", (await Post("jordan", $"/vetoable/changesets/{revert.Id}/approve")).Status);
        Assert.Equal(7000m, Db(db => db.Customers.Single(c => c.Id == 3).CreditLimit));

        var refund = Proposed(await Chat("priya", "refund 520 for order 10253")); // over $500: two approvals (RefundApprovalPolicy)
        await Post("nora", $"/vetoable/changesets/{refund}/approve");
        var r = await Post("marcus", $"/vetoable/changesets/{refund}/approve");
        Assert.Equal("Applied", r.Status);
        var res = await As("nora").PostAsJsonAsync($"/vetoable/changesets/{refund}/revert", new { });
        Assert.Equal(422, (int)res.StatusCode);
        Assert.Contains("taken back automatically", await res.Content.ReadAsStringAsync()); // in people's words, never "declare Undo"
    }

    [Fact]
    public async Task Nobody_signed_in_cannot_chat()
    {
        var res = await _app.CreateClient().PostAsJsonAsync("/chat", new { text = "refund 1 for order 10248" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Records_read_in_peoples_words_and_references_are_record_numbers_not_amounts()
    {
        // ADR 0016 §18 (QA pass 6, P9): Refund.OrderId has no navigation, yet it names an Order - text, never "10,249".
        var res = await As("priya").PostAsJsonAsync("/vetoable/changesets",
            new { action = "refunds.issue", arguments = new { orderId = 10249, amount = 10m, reason = "chipped", orderLineId = 4 } });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var card = (await res.Content.ReadFromJsonAsync<JsonElement>(Web));
        var changes = card.GetProperty("changes").EnumerateArray().ToList();
        var refund = changes.Single(c => c.GetProperty("entity").GetString() == "Refund");
        var types = refund.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("field").GetString()!, f => f.GetProperty("type").GetString());
        Assert.Equal(("text", "text", "money"), (types["OrderId"], types["OrderLineId"], types["Amount"]));
        var line = changes.Single(c => c.GetProperty("entity").GetString() == "OrderLine");
        Assert.Equal("Order line", line.GetProperty("entityLabel").GetString());
        Assert.EndsWith("· Order line 4", card.GetProperty("title").GetString());
    }
}
