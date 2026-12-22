using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0029 over HTTP: /audit/verify fails and names the element when the stored suggestion was edited in the database (finding 5);
/// self-approval works only in Development and is shown on the card; who is offered Apply.
/// </summary>
public class EvidenceHttpTests
{
    private const string P = "/vetoable/changesets", A = "/vetoable/audit";

    private static Task<(int Status, JsonElement Body, string? ETag)> Get(WebShop shop, string who, string path) => shop.Http(shop.Token(who)).Send(HttpMethod.Get, path);
    private static Task<(int Status, JsonElement Body, string? ETag)> Post(WebShop shop, string who, string path, object? body = null) => shop.Http(shop.Token(who)).Send(HttpMethod.Post, path, body ?? new { });

    private static async Task<Guid> Propose(WebShop shop, string who, decimal amount) =>
        (await Post(shop, who, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount, reason = "late" } })).Body.GetProperty("id").GetGuid();

    /// <summary>Edits the stored suggestion as someone with a database tool would: its JSON, and the status column with it.</summary>
    private static void EditStored(WebShop shop, Guid id, Action<JsonObject> edit) => shop.Query(db =>
    {
        var row = db.Set<ChangeSetRow>().Single(r => r.Id == id);
        var json = JsonNode.Parse(row.Json)!.AsObject();
        edit(json);
        row.Json = json.ToJsonString();
        row.Status = json["Status"]!.GetValue<string>();
        row.IsTrial = json["Origin"]!["IsTrial"]!.GetValue<bool>(); // the columns kept in step: what is found is found from the log
        return db.SaveChanges();
    });

    private static List<(string Code, string? Element)> Problems(JsonElement verify, Guid id) => verify.GetProperty("problems").EnumerateArray()
        .Where(p => p.GetProperty("changeSetId").GetGuid() == id && p.GetProperty("element").GetString() != "storedCopy").Select(p => (p.GetProperty("code").GetString()!, p.GetProperty("element").GetString())).ToList();

    [Fact]
    public async Task Verify_fails_and_names_the_element_when_the_diff_the_status_an_approval_the_applied_diff_or_the_origin_was_edited()
    {
        await using var shop = new WebShop(b => b.Configuration["Vetoable:Auditors"] = "alex");
        var id = await Propose(shop, "jordan", 10);
        await Post(shop, "priya", $"{P}/{id}/approve", new { reason = "fine" });
        await Post(shop, "marcus", $"{P}/{id}/approve");
        Assert.Equal("Applied", (await Post(shop, "priya", $"{P}/{id}/apply")).Body.GetProperty("status").GetString());
        var stored = shop.Query(db => db.Set<ChangeSetRow>().Single(r => r.Id == id).Json);
        var intact = (await Get(shop, "priya", $"{A}/verify?changeSet={id}")).Body;
        Assert.True(intact.GetProperty("intact").GetBoolean(), intact.ToString());
        Assert.True((await Get(shop, "alex", $"{A}/verify")).Body.GetProperty("intact").GetBoolean());

        static JsonNode FirstField(JsonObject json, string diff) => json[diff]!["Changes"]![0]!["Fields"]![0]!;
        var edits = new (string Element, Action<JsonObject> Edit)[]
        {
            ("diff", j => FirstField(j, "Diff")["After"] = "999"),
            ("status", j => j["Status"] = "Reverted"),
            ("approvals", j => j["Approvals"]![0]!["ApproverId"] = "bob"),
            ("approvals", j => j["Approvals"]!.AsArray().RemoveAt(1)),
            ("appliedDiff", j => FirstField(j, "AppliedDiff")["After"] = "999"),
            ("origin", j => j["Origin"]!["IsTrial"] = true),
            ("requiredApprovals", j => j["RequiredApprovals"] = 1),
        };
        foreach (var (element, edit) in edits)
        {
            EditStored(shop, id, edit);
            var one = (await Get(shop, "alex", $"{A}/verify?changeSet={id}")).Body; // "intact" before: the chain was never touched
            Assert.False(one.GetProperty("intact").GetBoolean(), element);
            Assert.Equal(JsonValueKind.Null, one.GetProperty("firstBroken").ValueKind);
            Assert.All(one.GetProperty("entries").EnumerateArray(), e => Assert.Equal("ok", e.GetProperty("state").GetString()));
            Assert.Equal([("suggestion-changed", element)], Problems(one, id).Distinct());
            Assert.Contains(id.ToString(), one.GetProperty("problems")[0].GetProperty("text").GetString());
            var whole = (await Get(shop, "alex", $"{A}/verify")).Body; // the whole log says the same
            Assert.False(whole.GetProperty("intact").GetBoolean(), element);
            Assert.Equal([("suggestion-changed", element)], Problems(whole, id).Distinct());
            var export = await shop.Http(shop.Token("alex")).GetStringAsync($"{A}/export"); // and so does the export's last line
            Assert.Contains($"\"element\":\"{element}\"", export.TrimEnd().Split('\n')[^1]);
            shop.Query(db => db.Set<ChangeSetRow>().Where(r => r.Id == id).ExecuteUpdate(s => s.SetProperty(r => r.Json, stored).SetProperty(r => r.Status, "Applied").SetProperty(r => r.IsTrial, false)));
        }
        Assert.True((await Get(shop, "alex", $"{A}/verify")).Body.GetProperty("intact").GetBoolean());
    }

    [Fact]
    public async Task An_entry_says_its_hash_version_and_a_wrong_one_is_found()
    {
        await using var shop = new WebShop(b => b.Configuration["Vetoable:Auditors"] = "alex");
        var id = await Propose(shop, "jordan", 10);
        var entry = (await Get(shop, "alex", $"{A}?changeSet={id}")).Body.GetProperty("items")[0];
        Assert.Equal(2, entry.GetProperty("hashVersion").GetInt32());
        Assert.StartsWith("{\"actionName\":\"refunds.issue\",\"signatureHash\":", entry.GetProperty("payloadJson").GetString());
        shop.Query(db => db.Set<AuditRow>().Where(r => r.ChangeSetId == id).ExecuteUpdate(s => s.SetProperty(r => r.HashVersion, 1)));
        Assert.Equal("entry-changed", (await Get(shop, "alex", $"{A}/verify?changeSet={id}")).Body.GetProperty("problems")[0].GetProperty("code").GetString());
        shop.Query(db => db.Set<AuditRow>().Where(r => r.ChangeSetId == id).ExecuteUpdate(s => s.SetProperty(r => r.HashVersion, 7)));
        Assert.Equal("unknown-version", (await Get(shop, "alex", $"{A}/verify")).Body.GetProperty("problems")[0].GetProperty("code").GetString());
    }

    private static WebShop SelfApproving(string environment) => new(
        vetoable: v => v.Options = v.Options with { AllowSelfApprovalInDevelopment = true }, environment: environment);

    [Fact]
    public void The_hosts_environment_decides_not_an_option_that_says_development()
    {
        // Before: EnvironmentName = "Development" in the options beat the host's real environment, so configuration alone enabled it.
        var ex = Assert.Throws<InvalidOperationException>(() => new WebShop(environment: Environments.Production,
            vetoable: v => v.Options = v.Options with { AllowSelfApprovalInDevelopment = true, EnvironmentName = Environments.Development }));
        Assert.Contains("this is the 'Production' environment", ex.Message);
    }

    [Fact]
    public async Task With_the_demo_user_directory_the_check_inside_the_transaction_still_finds_the_person_of_the_request()
    {
        // CurrentRequestUserDirectory knows only the person of the HTTP request: it reads IHttpContextAccessor, which lives on the flow.
        await using var shop = new WebShop(environment: Environments.Development,
            configure: b =>
            {
                b.Services.AddHttpContextAccessor();
                b.Services.AddScoped<IVetoableUserDirectory, CurrentRequestUserDirectory>();
                b.Services.AddScoped<Vetoable.EntityFrameworkCore.Tests.HoldService>();
                b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ProposeAction("orders.hold"), x => x.RequireRole("support")));
            },
            vetoable: v => { v.AddActions<Vetoable.EntityFrameworkCore.Tests.HoldService>(); v.Options = v.Options with { AllowSelfApprovalInDevelopment = true }; });
        shop.Users.Roles["dana"] = ["support", "manager"];
        var id = (await Post(shop, "dana", P, new { action = "orders.hold", arguments = new { orderId = 1048, note = "check" } })).Body.GetProperty("id").GetGuid();
        Assert.Equal("Approved", (await Post(shop, "dana", $"{P}/{id}/approve")).Body.GetProperty("status").GetString());
        var applied = (await Post(shop, "dana", $"{P}/{id}/apply")).Body;
        Assert.Equal("Applied", applied.GetProperty("status").GetString()); // before: "lost the right" inside the transaction, Failed for good
        Assert.Equal("OnHold", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }

    [Fact]
    public async Task Apply_refuses_a_stored_suggestion_that_is_not_what_its_log_describes_and_says_so_on_the_card()
    {
        await using var shop = new WebShop();
        var id = await Propose(shop, "jordan", 10);
        await Post(shop, "priya", $"{P}/{id}/approve");
        await Post(shop, "marcus", $"{P}/{id}/approve");
        EditStored(shop, id, j => j["Action"]!["ArgumentsJson"] = "{\"orderId\":1048,\"amount\":45,\"reason\":\"late\"}");
        var card = (await Post(shop, "priya", $"{P}/{id}/apply")).Body;
        Assert.Equal("Failed", card.GetProperty("status").GetString());
        Assert.Equal("record-mismatch", card.GetProperty("statusReason").GetProperty("code").GetString());
        Assert.Contains("(action)", card.GetProperty("statusReason").GetProperty("text").GetString());
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Self_approval_switched_on_outside_development_stops_the_app_at_startup_with_a_plain_message(string environment)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SelfApproving(environment));
        Assert.Equal($"AllowSelfApprovalInDevelopment is on, but this is the '{environment}' environment. The author may approve their own suggestion only in Development; switch it off.", ex.Message);
    }

    [Fact]
    public async Task In_development_a_self_approval_is_marked_on_the_card_and_in_the_audit_entry_and_nobody_elses_is()
    {
        await using var shop = SelfApproving(Environments.Development);
        shop.Users.Roles["dana"] = ["support", "manager"]; // may ask and may approve
        var id = await Propose(shop, "dana", 10);
        Assert.Equal(200, (await Post(shop, "dana", $"{P}/{id}/approve", new { reason = "demo" })).Status); // their own: only with the switch
        var card = (await Post(shop, "priya", $"{P}/{id}/approve")).Body;
        Assert.Equal([("dana", true), ("priya", false)],
            card.GetProperty("decisions").EnumerateArray().Select(d => (d.GetProperty("approverId").GetString()!, d.GetProperty("selfApprovalInDevelopment").GetBoolean())));
        var payloads = shop.Query(db => db.Set<AuditRow>().Where(r => r.ChangeSetId == id).OrderBy(r => r.Seq).Select(r => r.PayloadJson).ToList());
        Assert.EndsWith("\"selfApprovalInDevelopment\":true}", payloads[1]);
        Assert.EndsWith("\"selfApprovalInDevelopment\":false}", payloads[2]);
        Assert.True((await Get(shop, "priya", $"{A}/verify?changeSet={id}")).Body.GetProperty("intact").GetBoolean());
    }

    [Fact]
    public async Task Without_the_switch_the_author_cannot_approve_in_any_environment_and_no_decision_is_marked()
    {
        await using var shop = new WebShop(environment: Environments.Development);
        shop.Users.Roles["dana"] = ["support", "manager"];
        var id = await Propose(shop, "dana", 10);
        Assert.Equal(403, (await Post(shop, "dana", $"{P}/{id}/approve")).Status);
        var card = (await Post(shop, "priya", $"{P}/{id}/approve")).Body;
        Assert.False(card.GetProperty("decisions")[0].GetProperty("selfApprovalInDevelopment").GetBoolean());
    }

    [Fact]
    public async Task Apply_is_offered_to_the_author_once_others_fully_approved_and_the_button_and_the_refusal_agree()
    {
        await using var shop = new WebShop();
        shop.Users.Roles["dana"] = ["support", "manager"];
        var id = await Propose(shop, "dana", 10);
        await Post(shop, "priya", $"{P}/{id}/approve");
        Assert.False((await Get(shop, "dana", $"{P}/{id}")).Body.GetProperty("canApply").GetBoolean()); // one of two: not yet
        await Post(shop, "marcus", $"{P}/{id}/approve");
        Assert.True((await Get(shop, "dana", $"{P}/{id}")).Body.GetProperty("canApply").GetBoolean()); // fully approved by others: applying decides nothing
        Assert.False((await Get(shop, "dana", $"{P}/{id}")).Body.GetProperty("canApprove").GetBoolean());

        // Someone edits the author's own "approval" in and one of the others out: the status still says Approved.
        EditStored(shop, id, j =>
        {
            var approvals = j["Approvals"]!.AsArray();
            var own = approvals[1]!.DeepClone();
            own["ApproverId"] = "dana";
            approvals[1] = own;
        });
        Assert.False((await Get(shop, "dana", $"{P}/{id}")).Body.GetProperty("canApply").GetBoolean());
        var refused = await Post(shop, "dana", $"{P}/{id}/apply");
        Assert.Equal(403, refused.Status);
        Assert.Contains("only what others have fully approved", refused.Body.GetProperty("detail").GetString());
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
    }
}
