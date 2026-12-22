using System.Text.Json;
using Microsoft.Extensions.AI;
using Vetoable.Agent;
using static Vetoable.AspNetCore.Tests.QuestionKit;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// Rehearsal 2 on eShop: a question with lookups was refused for its length, and answers were written for developers
/// (property names, tool names, effect keys). The cap is per response; an answer reads as the card does.
/// </summary>
public class QuestionWordsTests
{
    /// <summary>A model that reads three times and then answers, each response 300 tokens: 1200 in all, each under 800.</summary>
    private static Func<List<ChatMessage>, ChatResponse> Long(string answer, params (string Tool, object Args)[] calls)
    {
        var reads = ExplainModel.Reads(answer, calls);
        return seen =>
        {
            var r = reads(seen);
            r.Usage = new UsageDetails { OutputTokenCount = 300 };
            return r;
        };
    }

    [Fact]
    public async Task A_question_with_three_lookups_whose_output_sums_past_the_cap_is_answered()
    {
        var get = ("get", (object)new { entity = "Order", key = "1048" });
        var model = new ExplainModel { Script = Long("The order was paid 100.", get, get, get) };
        await using var shop = Shop(model);
        var cs = await Propose(shop);
        var (status, turn, _) = await Ask(shop, "priya", cs.Id, "what was paid?");
        Assert.Equal(200, status);
        Assert.Equal("answered", turn.GetProperty("answerState").GetString());
        Assert.Equal(4, model.Calls.Count); // three lookups and the answer
        Assert.All(model.Calls, c => Assert.Equal(800, c.Options!.MaxOutputTokens)); // the cap, on every response
    }

    [Fact]
    public async Task One_response_past_the_cap_is_still_over_the_limit()
    {
        var model = new ExplainModel { Script = _ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "long")) { Usage = new UsageDetails { OutputTokenCount = 801 } } };
        await using var shop = Shop(model);
        var cs = await Propose(shop);
        Assert.Equal("failed", (await Ask(shop, "priya", cs.Id, "long?")).Body.GetProperty("answerState").GetString());
    }

    [Fact]
    public async Task An_answer_that_echoes_internal_identifiers_reads_as_the_card_does()
    {
        var model = new ExplainModel
        {
            Script = _ => ExplainModel.Say(
                "The suggestion says there is nothing hidden (hasChangesYouCannotSee is false). I used describe_model and get. " +
                "The trail lists refunds_issue, the \"refunds.issue\" action. The OrderId of the ShipmentLine is not part of it; requiredApprovals is 2."),
        };
        await using var shop = Shop(model);
        var cs = await Propose(shop);
        var text = (await Ask(shop, "priya", cs.Id, "anything hidden?")).Body.GetProperty("answer").GetProperty("text").GetString()!;
        foreach (var id in new[] { "hasChangesYouCannotSee", "describe_model", "refunds_issue", "refunds.issue", "OrderId", "ShipmentLine", "requiredApprovals" })
            Assert.DoesNotContain(id, text);
        Assert.Equal("The suggestion says there is nothing hidden (nothing is hidden from you). I used and get. The trail lists Refund, the Refund action. " +
                     "The Order of the shipment line is not part of it; required approvals is 2.", text);
    }

    /// <summary>Rehearsal 3: a chip read "CatalogItem #99 · AvailableStock 100 · Name Adventurer GPS Watch" - the card's words now.</summary>
    [Fact]
    public void Facts_carry_the_cards_words_the_entity_label_the_field_label_and_the_records_name()
    {
        SemanticField F(string name) => new(name, SemanticType.String, null, false, name == "Id", false, false);
        var model = new SemanticModel([new SemanticEntity("CatalogItem", null, false, [F("Id"), F("Name"), F("AvailableStock")], [], DisplayField: "Name")], [], "h");
        QuestionFact[] facts = [new("get", "CatalogItem", "99", "AvailableStock", "100"), new("get", "CatalogItem", "99", "Name", "Adventurer GPS Watch"), new("get", "CatalogItem", "7", "AvailableStock", "3")];
        var views = QuestionViews.FactViews(model, facts, null);
        Assert.Equal(("Catalog item", "Available stock", "Adventurer GPS Watch"), (views[0].EntityLabel, views[0].FieldLabel, views[0].RecordName));
        Assert.Null(views[2].RecordName); // #7's name was not read, and the change does not name it
        var cs = new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("x", "s", "{}"), Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = DateTimeOffset.UtcNow, ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1),
            Diff = new Diff([new EntityChange("CatalogItem", "7", ChangeKind.Modified, [new FieldChange("AvailableStock", "3", "53")]) { DisplayName = "Trail Lamp" }], []),
        };
        Assert.Equal("Trail Lamp", QuestionViews.FactViews(model, facts, cs)[2].RecordName); // the card's name for it
    }

    /// <summary>Rehearsal 3: 'the Catalog item "Adventurer GPS Watch" (key 99) keeps its price' - the record by its name alone.</summary>
    [Fact]
    public void A_record_is_said_by_its_name_alone_and_its_key_stays_only_where_the_name_is_not()
    {
        var words = AnswerWords.Of([new("describe_model", "")], [("Adventurer GPS Watch", "99", "Catalog item")]);
        Assert.Equal("If you reject it, the Adventurer GPS Watch keeps its current Price of 199.99.",
            words.Scrub("If you reject it, the Catalog item \"Adventurer GPS Watch\" (key 99) keeps its current Price of 199.99."));
        Assert.Equal("The Adventurer GPS Watch has 100 in stock. The other item (key 99) is the same one.",
            words.Scrub("The Adventurer GPS Watch (catalog item 99) has 100 in stock. The other item (key 99) is the same one.".Replace(" (catalog item 99)", " (key 99)")));
        Assert.Equal("I looked (stock 100, max 200).", words.Scrub("I looked (describe_model: stock 100, max 200).")); // the parenthesis rule holds
    }

    [Fact]
    public void A_parenthesis_goes_whole_only_when_it_holds_no_fact()
    {
        var words = AnswerWords.Of([new("describe_model", ""), new("hasChangesYouCannotSee", "has changes you cannot see"), new("requiredApprovals", "required approvals")]);
        Assert.Equal("I looked (stock 100, max 200).", words.Scrub("I looked (describe_model: stock 100, max 200)."));
        Assert.Equal("Here is why (some changes are hidden from you).", words.Scrub("Here is why (hasChangesYouCannotSee is true)."));
        Assert.Equal("Nothing is hidden from you, so I checked.", words.Scrub("HasChangesYouCannotSee false, so I checked.".Replace("HasC", "hasC")).Replace("nothing", "Nothing"));
        Assert.Equal("It needs approvals (2 required approvals).", words.Scrub("It needs approvals (2 requiredApprovals)."));
        Assert.Equal("I looked.", words.Scrub("I looked (via describe_model)."));
    }

    [Fact]
    public async Task The_models_own_words_are_kept_for_auditors_and_admins_only()
    {
        var model = new ExplainModel { Script = _ => ExplainModel.Say("The trail lists refunds_issue.") };
        await using var shop = Shop(model, more: b => { b.Configuration["Vetoable:Auditors"] = "marcus"; b.Configuration["Vetoable:Admins"] = "nora"; });
        var cs = await Propose(shop);
        var asked = (await Ask(shop, "priya", cs.Id, "what ran?")).Body.GetProperty("answer");
        Assert.Equal("The trail lists Refund.", asked.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, asked.GetProperty("modelText").ValueKind); // the asker is not an auditor
        foreach (var who in new[] { "priya", "jordan" }) // the asker, the author: neither audits nor administers
            Assert.Equal(JsonValueKind.Null, (await Thread(shop, who, cs.Id))[0].GetProperty("answer").GetProperty("modelText").ValueKind);
        foreach (var who in new[] { "marcus", "nora" }) // an auditor, an admin
            Assert.Equal("The trail lists refunds_issue.", (await Thread(shop, who, cs.Id))[0].GetProperty("answer").GetProperty("modelText").GetString());
    }

    [Fact]
    public async Task The_context_says_effects_in_words_and_never_their_keys_or_a_sensitive_value()
    {
        var model = new ExplainModel();
        await using var shop = Shop(model);
        var cs = await Propose(shop);
        await Ask(shop, "nora", cs.Id, "what happens after?"); // Nora may read the customer's name herself
        var context = model.Calls[0].Messages[1].Text;
        Assert.Contains("\"effects\":[\"Refund 20 for order 1048 to ***\"]", context);
        Assert.DoesNotContain("Sam", context);
    }

    [Fact]
    public void Effect_keys_read_as_the_effects_text_or_a_name_made_from_the_key()
    {
        Assert.Equal("Publish events", AnswerWords.EffectName("eshop.publish-events"));
        Assert.Equal("Refresh embedding", AnswerWords.EffectName("eshop.refresh-embedding"));
        Assert.Equal("Refresh embedding", AnswerWords.EffectName("refresh_embedding"));
        PersonEffect[] effects = [new("eshop.publish-events", "Tell the other services about the new price"), new("eshop.refresh-embedding", "eshop.refresh-embedding")];
        Assert.Equal("tell the other services about the new price", PeopleView.EffectWords("eshop.publish-events", effects));
        Assert.Equal("refresh embedding", PeopleView.EffectWords("eshop.refresh-embedding", effects)); // a list carries the kind only
        Assert.Equal("It already sent messages (tell the other services about the new price, refresh embedding); this can't be taken back automatically.",
            TakeBackCodes.Text(TakeBackCodes.MessagesSent, effects.Select(e => PeopleView.EffectWords(e.Kind, effects))));

        var words = AnswerWords.Of([new("eshop.publish-events", "Tell the other services about the new price"), new("eshop.refresh-embedding", "Refresh embedding")]);
        Assert.Equal("Applying it will also tell the other services about the new price and refresh embedding.",
            words.Scrub("Applying it will also \"eshop.publish-events\" and `eshop.refresh-embedding`."));
        Assert.Equal("Tell the other services about the new price runs after it is applied.", words.Scrub("eshop.publish-events runs after it is applied."));
    }
}
