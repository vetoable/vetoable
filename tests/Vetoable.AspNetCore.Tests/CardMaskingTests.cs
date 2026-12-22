using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0016 §14, the safety net (sandbox review): a sensitive value an app copied into its text reaches no person - title,
/// summary, effects, origin - while the agent's view masks it too. Order.Customer is sensitive in the test shop.
/// </summary>
public class CardMaskingTests
{
    private const string P = "/vetoable/changesets";
    private const string Email = "laurence.lebihan@bon-app.example";

    private static async Task<(WebShop Shop, Guid Id)> Proposed(string reason)
    {
        var shop = new WebShop();
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Customer, Email)));
        var call = shop.Services.GetRequiredService<Vetoable.ActionRegistry>().Call("refunds.issue", new { orderId = 1048, amount = 5m, reason });
        var cs = await shop.Services.GetRequiredService<ChangeSetService>()
            .ProposeAsync(call, Principal.Human("jordan").Via(Principal.Agent("agent:refunds")), InitiatorKind.Agent); // with an origin
        return (shop, cs.Id);
    }

    private static string PeopleText(JsonElement cs) => string.Join("\n",
        cs.GetProperty("title").GetRawText(), cs.GetProperty("summary").GetRawText(), cs.GetProperty("effects").GetRawText(), cs.GetProperty("agentWork").GetRawText());

    [Fact]
    public async Task A_sensitive_value_is_never_in_the_title_summary_effects_or_origin()
    {
        var (shop, id) = await Proposed($"Tell {Email} it is on its way");
        await using var _ = shop;
        var cs = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"{P}/{id}")).Body;
        Assert.DoesNotContain(Email, PeopleText(cs), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Tell *** it is on its way", cs.GetProperty("summary").GetString());
        var effect = cs.GetProperty("effects")[0];
        Assert.Equal("Refund 5 for order 1048 to ***", effect.GetProperty("text").GetString()); // the app wrote the customer into its email
        Assert.Equal("Order 1048", cs.GetProperty("title").GetString()!.Split(" · ")[1]); // keys verbatim
    }

    [Fact]
    public async Task A_list_carries_the_effects_kinds_and_the_summary_masked_like_the_card()
    {
        var (shop, _) = await Proposed($"Tell {Email} it is on its way");
        await using var __ = shop;
        var item = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, P)).Body.GetProperty("items")[0];
        Assert.DoesNotContain(Email, item.GetRawText().Replace(item.GetProperty("changes").GetRawText(), ""), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Tell *** it is on its way", item.GetProperty("summary").GetString()); // the card's line, masked (ADR 0016 §14)
        Assert.Equal("email", item.GetProperty("effects")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task The_values_come_from_the_rows_the_change_touches_and_the_records_they_refer_to()
    {
        var (shop, id) = await Proposed("late");
        await using var _ = shop;
        var sensitive = shop.Services.GetRequiredService<ISensitiveValues>();
        var cs = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default))!;
        Assert.Contains(Email, await sensitive.OfAsync(cs, default)); // the order it changes
        // A change that only creates a refund: its order is the record the new row refers to.
        var only = cs with { Diff = new Diff([cs.Diff.Changes.Single(c => c.Entity == "Refund")], []) };
        Assert.Contains(Email, await sensitive.OfAsync(only, default));
        Assert.Equal("a *** b ***", PersonCard.Mask($"a {Email.ToUpperInvariant()} b {Email}", [Email]));
    }
}
