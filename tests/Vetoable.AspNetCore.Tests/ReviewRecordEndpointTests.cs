using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0024 step 1: GET /vetoable/review-record - the right, the counts, and the reasons only for suggestions the viewer may see.</summary>
public class ReviewRecordEndpointTests
{
    private const string R = "/vetoable/review-record";
    private static readonly Principal Assistant = Principal.Agent("agent:assistant");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static WebShop Shop(string? viewers = "bob,priya,jordan") => new(b => { if (viewers is not null) b.Configuration["Vetoable:ReviewRecordViewers"] = viewers; });

    private static ChangeSet Make(string who, ChangeSetStatus status, DateTimeOffset at, string? reason = null, string action = "orders.hold") => new()
    {
        Id = Guid.NewGuid(), Version = 1, Status = status, Author = Principal.Human(who).Via(Assistant), Initiator = InitiatorKind.Agent,
        Action = new ActionCall(action, "sig", "{}"), Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = at, ExpiresAtUtc = at.AddDays(7),
        Diff = new Diff([new EntityChange("Order", "1048", ChangeKind.Modified, [new FieldChange("Status", "Open", "Held")])], []),
        Approvals = reason is null ? [] : [new Approval("priya", Decision.Reject, at.AddHours(1), reason)],
    };

    private static async Task Put(WebShop shop, params ChangeSet[] all)
    {
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        foreach (var cs in all) await store.InsertAsync(cs, new AuditDraft(cs.Id, "Proposed", cs.Author.Id, cs.CreatedAtUtc, "{}"), [], default);
    }

    private static Task<(int Status, JsonElement Body, string? ETag)> Get(WebShop shop, string? who, string query = "") =>
        shop.Http(who is null ? null : shop.Token(who)).Send(HttpMethod.Get, R + query);

    [Fact]
    public async Task Without_the_right_the_answer_is_403_and_the_right_is_closed_by_default()
    {
        await using var shop = Shop();
        await Put(shop, Make("jordan", ChangeSetStatus.Applied, Now.AddDays(-1)));
        Assert.Equal(403, (await Get(shop, "marcus")).Status); // signed in, not on the list
        Assert.Equal(401, (await Get(shop, null)).Status);
        Assert.Equal(401, (await shop.Http(shop.Token("bob", actor: "agent:assistant")).Send(HttpMethod.Get, R)).Status); // never through an agent
        Assert.Equal(200, (await Get(shop, "jordan")).Status);
        await using var closed = Shop(viewers: null);
        Assert.Equal(403, (await Get(closed, "jordan")).Status);
        Assert.False(await closed.Services.GetRequiredService<IVetoableAuthorizer>().CanViewReviewRecordAsync(Principal.Human("jordan"), default));
    }

    [Fact]
    public async Task Meta_says_whether_I_may_see_it()
    {
        await using var shop = Shop("priya");
        Assert.True((await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("can").GetProperty("viewReviewRecord").GetBoolean());
        Assert.False((await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("can").GetProperty("viewReviewRecord").GetBoolean());
        Assert.True((await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("features").GetProperty("reviewRecord").GetBoolean());
    }

    [Fact]
    public async Task Counts_are_per_agent_and_action_and_small_numbers_still_come_back_as_counts()
    {
        await using var shop = Shop();
        await Put(shop, Make("jordan", ChangeSetStatus.Applied, Now.AddDays(-2)), Make("jordan", ChangeSetStatus.Reverted, Now.AddDays(-2)),
            Make("jordan", ChangeSetStatus.Pending, Now.AddDays(-1)), Make("jordan", ChangeSetStatus.Applied, Now.AddDays(-40)), // outside the 30 days
            Make("jordan", ChangeSetStatus.Applied, Now.AddDays(-1), action: "prices.cut"));
        var (status, body, _) = await Get(shop, "priya");
        Assert.Equal(200, status);
        Assert.Equal(10, body.GetProperty("minDecided").GetInt32());
        var rows = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["orders.hold", "prices.cut"], rows.Select(r => r.GetProperty("action").GetString()));
        var hold = rows[0];
        Assert.Equal(("agent:assistant", 3, 2, 1, 1, 1), (hold.GetProperty("agent").GetString(), hold.GetProperty("suggested").GetInt32(), hold.GetProperty("decided").GetInt32(),
            hold.GetProperty("applied").GetInt32(), hold.GetProperty("takenBack").GetInt32(), hold.GetProperty("waiting").GetInt32()));
        Assert.Equal(0.5, hold.GetProperty("rightFirstTime").GetDouble());
        Assert.Equal(2, (await Get(shop, "priya", "?agent=agent:assistant")).Body.GetProperty("items").GetArrayLength());
        var one = (await Get(shop, "priya", "?action=prices.cut")).Body.GetProperty("items");
        Assert.Equal(1, one.GetArrayLength());
        Assert.Equal(0, (await Get(shop, "priya", "?agent=agent:nobody")).Body.GetProperty("items").GetArrayLength());
        Assert.Equal(5, (await Get(shop, "priya", $"?from={Now.AddDays(-60):yyyy-MM-dd}&to={Now.AddDays(1):yyyy-MM-dd}")).Body.GetProperty("items").EnumerateArray()
            .Sum(r => r.GetProperty("suggested").GetInt32())); // the wider window finds the old one too
    }

    [Fact]
    public async Task Reasons_of_suggestions_the_viewer_cannot_see_are_not_returned_but_the_counts_are_whole()
    {
        await using var shop = Shop();
        var bobs = Make("bob", ChangeSetStatus.Rejected, Now.AddDays(-3), "Too early for bob");
        var jordans = Make("jordan", ChangeSetStatus.Rejected, Now.AddDays(-2), "Too deep for clearance");
        var newest = Make("jordan", ChangeSetStatus.Rejected, Now.AddDays(-1), "Not this customer");
        await Put(shop, bobs, jordans, newest);

        // Bob may not approve and did not ask for the other two: his own reason only.
        var asBob = (await Get(shop, "bob")).Body.GetProperty("items")[0];
        Assert.Equal(3, asBob.GetProperty("rejected").GetInt32()); // the count is the whole window's
        Assert.Equal(["Too early for bob"], Reasons(asBob));
        // Priya may approve every one of them: all three, newest first.
        var asPriya = (await Get(shop, "priya")).Body.GetProperty("items")[0];
        Assert.Equal(["Not this customer", "Too deep for clearance", "Too early for bob"], Reasons(asPriya));
        Assert.Equal(["priya", "priya", "priya"], asPriya.GetProperty("reasons").EnumerateArray().Select(r => r.GetProperty("by").GetString()));
        Assert.False(asPriya.GetProperty("moreReasons").GetBoolean());
        Assert.DoesNotContain("Too deep", asBob.GetRawText());
    }

    private static List<string> Reasons(JsonElement row) => row.GetProperty("reasons").EnumerateArray().Select(r => r.GetProperty("reason").GetString()!).ToList();

    [Fact]
    public async Task At_most_twenty_reasons_come_back_and_more_is_said()
    {
        await using var shop = Shop();
        await Put(shop, Enumerable.Range(0, 23).Select(i => Make("jordan", ChangeSetStatus.Rejected, Now.AddHours(-i - 5), $"No {i}")).ToArray());
        var row = (await Get(shop, "priya")).Body.GetProperty("items")[0];
        Assert.Equal(23, row.GetProperty("rejected").GetInt32());
        Assert.Equal(20, row.GetProperty("reasons").GetArrayLength());
        Assert.Equal("No 0", Reasons(row)[0]);
        Assert.True(row.GetProperty("moreReasons").GetBoolean());
    }

    [Fact]
    public async Task The_rights_are_looked_at_for_no_more_than_two_hundred_rejections_a_row()
    {
        await using var shop = Shop();
        var others = Enumerable.Range(0, ReviewRecordEndpoints.MaySeeChecks).Select(i => Make("jordan", ChangeSetStatus.Rejected, Now.AddHours(-i - 5), $"Not bob's {i}")).ToList();
        await Put(shop, [.. others, Make("bob", ChangeSetStatus.Rejected, Now.AddDays(-20), "Bob's, too old to be reached")]);
        var asBob = (await Get(shop, "bob")).Body.GetProperty("items")[0];
        Assert.Equal(ReviewRecordEndpoints.MaySeeChecks + 1, asBob.GetProperty("rejected").GetInt32()); // still counted
        Assert.Empty(Reasons(asBob)); // the looking stopped first
        Assert.True(asBob.GetProperty("moreReasons").GetBoolean()); // and rejections were left unchecked: more may follow
    }

    [Theory]
    [InlineData("?from=yesterday")]
    [InlineData("?to=never")]
    [InlineData("?from=2026-12-10&to=2026-12-09")]
    [InlineData("?from=2026-12-10&to=2026-12-10")]
    [InlineData("?from=2024-01-01&to=2026-12-10")]
    public async Task A_window_that_is_not_one_is_a_bad_request(string query)
    {
        await using var shop = Shop();
        Assert.Equal(400, (await Get(shop, "priya", query)).Status);
    }
}
