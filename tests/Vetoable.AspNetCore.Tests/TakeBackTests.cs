using System.Text.Json;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0016 §18 (QA pass 6, P4): a change says up front whether it can really be taken back, and why not in people's words;
/// a take-back refused anyway never answers in developer words.
/// </summary>
public class TakeBackTests
{
    private const string P = "/vetoable/changesets";

    private static async Task<(WebShop Shop, Guid Id)> Applied(object proposal)
    {
        var shop = new WebShop();
        var id = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, proposal)).Body.GetProperty("id").GetGuid();
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { }); // refunds need two
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{id}/apply");
        return (shop, id);
    }

    private static async Task<JsonElement> Get(WebShop shop, string who, Guid id) => (await shop.Http(shop.Token(who)).Send(HttpMethod.Get, $"{P}/{id}")).Body;

    [Fact]
    public async Task A_refund_that_emailed_the_customer_cannot_be_taken_back_and_says_so()
    {
        var (shop, id) = await Applied(new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 5m, reason = "late" } });
        await using var _ = shop;
        var cs = await Get(shop, "priya", id);
        Assert.Equal("Applied", cs.GetProperty("status").GetString());
        Assert.True(cs.GetProperty("canRevert").GetBoolean()); // the right
        Assert.False(cs.GetProperty("canTakeBack").GetBoolean()); // but no way back
        var why = cs.GetProperty("noTakeBack");
        Assert.Equal(("messages-sent", "email", "The customer was already emailed; this can't be taken back automatically."),
            (why.GetProperty("code").GetString(), why.GetProperty("params").GetProperty("kinds").GetString(), why.GetProperty("text").GetString()));

        var (status, problem, _) = await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/revert");
        Assert.Equal(422, status);
        Assert.Equal("The customer was already emailed; this can't be taken back automatically.", problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("Undo", problem.GetRawText());
    }

    [Fact]
    public async Task A_change_without_messages_can_be_taken_back_and_nobody_without_the_right_is_told_why_not()
    {
        var (shop, id) = await Applied(new { action = "vetoable.update_fields", arguments = new { entity = "Order", key = "1048", fields = new { Status = "Lost" } } });
        await using var _ = shop;
        var cs = await Get(shop, "priya", id);
        Assert.True(cs.GetProperty("canTakeBack").GetBoolean());
        Assert.Equal(JsonValueKind.Null, cs.GetProperty("noTakeBack").ValueKind);
        var author = await Get(shop, "jordan", id); // may not approve, so may not take back: no reason to give
        Assert.False(author.GetProperty("canTakeBack").GetBoolean());
        Assert.Equal(JsonValueKind.Null, author.GetProperty("noTakeBack").ValueKind);
        Assert.Equal(200, (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/revert")).Status);
    }

    [Fact]
    public void The_words_never_tell_people_to_declare_anything()
    {
        Assert.Equal("It already sent messages (webhook); this can't be taken back automatically.", TakeBackCodes.Text(TakeBackCodes.MessagesSent, ["webhook"]));
        Assert.Equal("Taking changes back is not set up in this app.", TakeBackCodes.Text(TakeBackCodes.NotSetUp, []));
    }
}
