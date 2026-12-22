using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §5: the change as a card shows it - people's words, value types, the data now - from the library.</summary>
public class CardTests
{
    private const string P = "/vetoable/changesets";

    private static WebShop Shop(string? currency = "USD") => new(b =>
    {
        b.Services.Replace(ServiceDescriptor.Singleton(new VetoableOptions { AutoApplyOnFinalApproval = false, Currency = currency }));
        b.Services.Replace(ServiceDescriptor.Singleton<IRowScopeCheck>(sp => new HiddenRows(
            new EfRowScopeCheck<ShopDb>(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<RowScopes>()))));
    });

    private static async Task<JsonElement> Propose(WebShop shop, decimal amount = 20m, string reason = "Napkins never arrived") =>
        (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount, reason } })).Body;

    private static async Task<JsonElement> Get(WebShop shop, string who, string path) => (await shop.Http(shop.Token(who)).Send(HttpMethod.Get, path)).Body;

    private static JsonElement Field(JsonElement cs, string entity, string field) =>
        cs.GetProperty("changes").EnumerateArray().First(c => c.GetProperty("entity").GetString() == entity)
            .GetProperty("fields").EnumerateArray().First(f => f.GetProperty("field").GetString() == field);

    [Fact]
    public async Task A_change_reads_in_peoples_words_never_its_code_name()
    {
        await using var shop = Shop();
        var id = (await Propose(shop)).GetProperty("id").GetGuid();
        var cs = await Get(shop, "priya", $"{P}/{id}");
        Assert.Equal("Refund", cs.GetProperty("actionLabel").GetString());
        Assert.Equal("Refund $20.00 · Order 1048", cs.GetProperty("title").GetString());
        Assert.Equal("Napkins never arrived", cs.GetProperty("summary").GetString());
        var why = cs.GetProperty("whyYou");
        Assert.Equal(("declared", "2"), (why.GetProperty("code").GetString(), why.GetProperty("params").GetProperty("required").GetString()));
        Assert.Contains("2 approvals", why.GetProperty("text").GetString());
        var refunded = Field(cs, "Order", "Refunded");
        Assert.Equal(("Refunded", "money", "USD"), (refunded.GetProperty("label").GetString(), refunded.GetProperty("type").GetString(), refunded.GetProperty("currency").GetString()));
        Assert.Equal(("Order", "text"), (Field(cs, "Refund", "OrderId").GetProperty("label").GetString(), Field(cs, "Refund", "OrderId").GetProperty("type").GetString())); // a reference: verbatim
        Assert.Equal(("text", JsonValueKind.Null), (Field(cs, "Order", "Status").GetProperty("type").GetString(), Field(cs, "Order", "Status").GetProperty("currency").ValueKind));
        Assert.All(cs.GetProperty("effects").EnumerateArray(), e => Assert.DoesNotContain("{{", e.GetProperty("text").GetString()));
        Assert.DoesNotContain("refunds.issue", cs.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Without_a_currency_money_is_a_plain_amount_and_the_title_says_no_symbol()
    {
        await using var shop = Shop(currency: null);
        var cs = await Propose(shop, 7.5m);
        Assert.Equal("Refund 7.50 · Order 1048", cs.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, Field(cs, "Order", "Refunded").GetProperty("currency").ValueKind);
    }

    [Fact]
    public async Task Data_that_moved_under_a_waiting_change_shows_now_and_out_of_date_on_its_own_answer_only()
    {
        await using var shop = Shop();
        var id = (await Propose(shop)).GetProperty("id").GetGuid();
        var fresh = await Get(shop, "priya", $"{P}/{id}");
        Assert.False(fresh.GetProperty("outOfDate").GetBoolean());
        static IEnumerable<JsonElement> Fields(JsonElement cs) => cs.GetProperty("changes").EnumerateArray().SelectMany(c => c.GetProperty("fields").EnumerateArray());
        Assert.All(Fields(fresh), f => Assert.Equal(JsonValueKind.Null, f.GetProperty("now").ValueKind)); // nothing moved: no now anywhere

        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Refunded, 5m))); // a clerk, meanwhile
        var moved = await Get(shop, "priya", $"{P}/{id}");
        Assert.True(moved.GetProperty("outOfDate").GetBoolean());
        Assert.Equal("5", Field(moved, "Order", "Refunded").GetProperty("now").GetString());
        Assert.Equal(["Refunded"], Fields(moved).Where(f => f.GetProperty("now").ValueKind != JsonValueKind.Null).Select(f => f.GetProperty("field").GetString()));
        var (_, decided, _) = await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        Assert.True(decided.GetProperty("outOfDate").GetBoolean()); // every decision answers with it
        var listed = (await Get(shop, "priya", P)).GetProperty("items")[0];
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("outOfDate").ValueKind); // lists do not read the rows
        Assert.Equal(JsonValueKind.Null, Field(listed, "Order", "Refunded").GetProperty("now").ValueKind);

        ((HiddenRows)shop.Services.GetRequiredService<IRowScopeCheck>()).Hidden.Add(("jordan", "Order:1048"));
        var author = await Get(shop, "jordan", $"{P}/{id}");
        Assert.False(author.GetProperty("outOfDate").GetBoolean()); // a row outside his scope is not read for him
        Assert.DoesNotContain(author.GetProperty("changes").EnumerateArray(), c => c.GetProperty("entity").GetString() == "Order"); // nor is the row itself shown to him
        Assert.True(author.GetProperty("hasChangesYouCannotSee").GetBoolean());
    }

    [Fact]
    public async Task A_row_deleted_meanwhile_makes_the_change_out_of_date()
    {
        await using var shop = Shop();
        var id = (await Propose(shop)).GetProperty("id").GetGuid();
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteDelete());
        Assert.True((await Get(shop, "priya", $"{P}/{id}")).GetProperty("outOfDate").GetBoolean());
    }

    [Fact]
    public async Task A_take_back_is_named_after_what_it_takes_back_and_says_why_it_needs_as_many_approvals()
    {
        await using var shop = Shop();
        var id = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P,
            new { action = "vetoable.update_fields", arguments = new { entity = "Order", key = "1048", fields = new { Status = "Lost" } } })).Body.GetProperty("id").GetGuid();
        var original = await Get(shop, "priya", $"{P}/{id}");
        Assert.Equal("policy", original.GetProperty("whyYou").GetProperty("code").GetString()); // one approval, the app's default policy
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{id}/apply");
        var revert = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/revert")).Body;
        Assert.Equal("Take back: " + original.GetProperty("title").GetString(), revert.GetProperty("title").GetString());
        Assert.EndsWith("· Order 1048", original.GetProperty("title").GetString());
        Assert.DoesNotContain("vetoable.", original.GetProperty("title").GetString());
        Assert.Equal("revert", revert.GetProperty("whyYou").GetProperty("code").GetString());
        Assert.Equal(id.ToString(), revert.GetProperty("whyYou").GetProperty("params").GetProperty("original").GetString());
        Assert.False(revert.GetProperty("outOfDate").GetBoolean()); // waiting, and the order is as the take-back saw it
    }

    [Fact]
    public void An_effect_reads_without_placeholders_and_the_policy_reason_has_its_own_code()
    {
        Assert.Equal("Receipt for refund the new refund of order 1048", EffectText.ForPeople("Receipt for refund {{ref Refund +1}} of order 1048"));
        var at = DateTimeOffset.UtcNow;
        var cs = new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("tickets.close", "s", "{}"), Diff = Diff.Empty, Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = at, ExpiresAtUtc = at,
        };
        Assert.Equal("policy", PersonCard.WhyYou(cs, null).Code);
        Assert.Equal("money", PersonCard.WhyYou(cs with { RequiredApprovals = 2, Action = cs.Action with { Category = ActionCategory.Money } }, null).Code);
        Assert.Equal("decision-about-person", PersonCard.WhyYou(cs with { RequiredApprovals = 2, Action = cs.Action with { Category = ActionCategory.DecisionAboutPerson } }, null).Code);
        Assert.Equal("Tickets close", PersonCard.ActionLabel("tickets.close", new PersonCard.Sources(null, null, null)));
        Assert.Equal(("Order", "Credit limit"), (PersonCard.Label("OrderId"), PersonCard.Label("CreditLimit")));
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "de-DE", "fr-FR", "" }) // a German server, a French one, invariant globalization: the same text
            {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(name);
                Assert.Equal("$49.90", PersonCard.Money(49.9m, "USD"));
                Assert.Equal("$1,234.50", PersonCard.Money(1234.5m, "USD"));
                Assert.Equal("€12.50", PersonCard.Money(12.5m, "EUR"));
                Assert.Equal("¥500", PersonCard.Money(500m, "JPY"));
                Assert.Equal("86.40 XQQ", PersonCard.Money(86.4m, "XQQ")); // a code the table does not know
                Assert.Equal("86.40", PersonCard.Money(86.4m, null));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }
}
