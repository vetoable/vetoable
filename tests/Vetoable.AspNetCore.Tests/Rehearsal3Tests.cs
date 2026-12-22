using static Vetoable.AspNetCore.Tests.QuestionKit;

namespace Vetoable.AspNetCore.Tests;

/// <summary>Rehearsal 3 on eShop: what the server sends so the windows can say it whole.</summary>
public class Rehearsal3Tests
{
    [Fact]
    public async Task The_reason_comes_whole_so_the_full_card_shows_it_all_and_lists_shorten_it_themselves()
    {
        const string reason = "Pre-weekend demand is selling the Adventurer GPS Watch quickly. Restocking 50 units brings stock from 100 to 150, under the 200-unit cap, so it stays in stock.";
        await using var shop = Shop(new ExplainModel());
        var cs = await Propose(shop, reason: reason);
        var card = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"{Q}/{cs.Id}")).Body;
        Assert.Equal(reason, card.GetProperty("summary").GetString()); // was cut at 120: "…150, under…"
        var list = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"{Q}?view=all")).Body.GetProperty("items");
        Assert.Contains(list.EnumerateArray(), c => c.GetProperty("summary").GetString() == reason);
    }

    [Fact]
    public void The_instructions_ask_for_plain_text_and_a_record_by_its_name_alone()
    {
        Assert.Contains("not markdown", Vetoable.Agent.VetoableAgent.BaseInstructions);
        Assert.Contains("no **bold**", Vetoable.Agent.VetoableAgent.BaseInstructions);
        var explain = Vetoable.Agent.ExplainAgent.Instructions(Vetoable.Agent.ExplainAgent.DataMarkers.New());
        Assert.Contains("Call a record by its name alone", explain);
        Assert.Contains("never \"the card's effects\"", explain);
    }
}
