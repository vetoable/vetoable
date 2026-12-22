using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0020 §4: a pending change by the same author with the same diff is a twin; each card shows its twins and warns that
/// approving both applies it twice - in lists and on the change's own answer, only twins the reader may see, gone once decided.
/// </summary>
public class SamePendingTests
{
    private const string P = "/vetoable/changesets";

    private sealed class Clock : IVetoableClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    }

    private static WebShop Shop(Clock? clock = null) => new(b =>
    {
        b.Services.Replace(ServiceDescriptor.Singleton(new VetoableOptions { AutoApplyOnFinalApproval = false, Currency = "USD" }));
        if (clock is not null) b.Services.Replace(ServiceDescriptor.Singleton<IVetoableClock>(clock));
    });

    private static async Task<JsonElement> Propose(WebShop shop, string who, decimal amount = 20m, string reason = "Napkins never arrived") =>
        (await shop.Http(shop.Token(who)).Send(HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount, reason } })).Body;

    private static async Task<JsonElement> Get(WebShop shop, string who, string path) => (await shop.Http(shop.Token(who)).Send(HttpMethod.Get, path)).Body;

    private static List<Guid> Twins(JsonElement card) => card.GetProperty("samePending").EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).ToList();

    [Fact]
    public async Task Two_pending_twins_point_at_each_other_and_warn_in_peoples_words()
    {
        await using var shop = Shop();
        var a = await Propose(shop, "jordan");
        var b = await Propose(shop, "jordan");
        var (ida, idb) = (a.GetProperty("id").GetGuid(), b.GetProperty("id").GetGuid());

        var cardA = await Get(shop, "priya", $"{P}/{ida}");
        var cardB = await Get(shop, "jordan", $"{P}/{idb}");
        Assert.Equal([idb], Twins(cardA));
        Assert.Equal([ida], Twins(cardB));
        Assert.Equal(a.GetProperty("createdAtUtc").GetDateTimeOffset(), cardB.GetProperty("samePending")[0].GetProperty("createdAtUtc").GetDateTimeOffset());
        var text = cardB.GetProperty("samePendingText");
        var date = a.GetProperty("createdAtUtc").GetDateTimeOffset().UtcDateTime.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("same-pending", text.GetProperty("code").GetString());
        Assert.Equal($"card from {date}", text.GetProperty("params").GetProperty("link").GetString());
        Assert.Equal($"The same change is already waiting for a decision — card from {date}. Approving both may apply part of it twice.", text.GetProperty("text").GetString()); // a refund adds a row and updates the order
        Assert.Equal("mixed", text.GetProperty("params").GetProperty("kind").GetString());

        // In a list too, read once for the page.
        var list = await Get(shop, "priya", $"{P}?view=waiting-for-me");
        var items = list.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("id").GetGuid());
        Assert.Equal([idb], Twins(items[ida]));
        Assert.Equal([ida], Twins(items[idb]));
    }

    [Fact]
    public async Task The_same_diff_with_another_reason_is_two_cards_with_their_own_reasons_both_warned()
    {
        await using var shop = new WebShop(b =>
        {
            b.Services.Replace(ServiceDescriptor.Singleton(new VetoableOptions { AutoApplyOnFinalApproval = false, Currency = "USD" }));
            b.Services.AddScoped<FlagService>();
            b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ProposeAction("orders.flag"), p => p.RequireRole("support")));
        }, v => v.AddActions<FlagService>());
        async Task<JsonElement> Flag(string reason) =>
            (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, new { action = "orders.flag", arguments = new { orderId = 1048, reason } })).Body;
        var a = await Flag("customer called twice");
        var b = await Flag("payment looks odd");
        var cardA = await Get(shop, "priya", $"{P}/{a.GetProperty("id").GetGuid()}");
        var cardB = await Get(shop, "priya", $"{P}/{b.GetProperty("id").GetGuid()}");
        Assert.Equal([b.GetProperty("id").GetGuid()], Twins(cardA));
        Assert.Equal([a.GetProperty("id").GetGuid()], Twins(cardB));
        Assert.Equal("customer called twice", cardA.GetProperty("summary").GetString());
        Assert.Equal("payment looks odd", cardB.GetProperty("summary").GetString());
        Assert.EndsWith("Only one of them can be applied; the other will go out of date.", cardA.GetProperty("samePendingText").GetProperty("text").GetString()); // an update only
        Assert.Equal("updates", cardA.GetProperty("samePendingText").GetProperty("params").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Twins_that_only_add_rows_would_be_applied_twice()
    {
        await using var shop = new WebShop(b =>
        {
            b.Services.Replace(ServiceDescriptor.Singleton(new VetoableOptions { AutoApplyOnFinalApproval = false, Currency = "USD" }));
            b.Services.AddScoped<CreditNoteService>();
            b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ProposeAction("notes.credit"), p => p.RequireRole("support")));
        }, v => v.AddActions<CreditNoteService>());
        async Task<JsonElement> Note() =>
            (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, new { action = "notes.credit", arguments = new { orderId = 1048, amount = 5m, reason = "goodwill" } })).Body;
        var a = await Note();
        var b = await Note();
        var text = (await Get(shop, "priya", $"{P}/{b.GetProperty("id").GetGuid()}")).GetProperty("samePendingText");
        Assert.EndsWith("Approving both applies it twice.", text.GetProperty("text").GetString());
        Assert.Equal("inserts", text.GetProperty("params").GetProperty("kind").GetString());
        await Note();
        var three = (await Get(shop, "priya", $"{P}/{a.GetProperty("id").GetGuid()}")).GetProperty("samePendingText");
        Assert.EndsWith("Approving more than one applies it more than once.", three.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Update_only_twins_say_the_others_go_out_of_date()
    {
        await using var shop = new WebShop(b =>
        {
            b.Services.Replace(ServiceDescriptor.Singleton(new VetoableOptions { AutoApplyOnFinalApproval = false, Currency = "USD" }));
            b.Services.AddScoped<FlagService>();
            b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ProposeAction("orders.flag"), p => p.RequireRole("support")));
        }, v => v.AddActions<FlagService>());
        async Task<JsonElement> Flag() =>
            (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, new { action = "orders.flag", arguments = new { orderId = 1048, reason = "odd" } })).Body;
        var a = await Flag();
        await Flag();
        await Flag();
        var text = (await Get(shop, "priya", $"{P}/{a.GetProperty("id").GetGuid()}")).GetProperty("samePendingText");
        Assert.EndsWith("Only one of them can be applied; the others will go out of date.", text.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Three_twins_say_how_many_and_link_the_oldest()
    {
        var clock = new Clock();
        await using var shop = Shop(clock);
        var a = await Propose(shop, "jordan");
        clock.UtcNow = clock.UtcNow.AddDays(2);
        var b = await Propose(shop, "jordan");
        clock.UtcNow = clock.UtcNow.AddDays(1);
        var c = await Propose(shop, "jordan");
        var card = await Get(shop, "priya", $"{P}/{c.GetProperty("id").GetGuid()}");
        Assert.Equal([a.GetProperty("id").GetGuid(), b.GetProperty("id").GetGuid()], Twins(card)); // oldest first
        Assert.StartsWith("The same change is already waiting for a decision — 2 cards, the oldest from 7 Dec.", card.GetProperty("samePendingText").GetProperty("text").GetString());
        Assert.Equal("7 Dec", card.GetProperty("samePendingText").GetProperty("params").GetProperty("date").GetString());
        Assert.EndsWith("Approving more than one may apply part of it more than once.", card.GetProperty("samePendingText").GetProperty("text").GetString());
    }

    [Fact]
    public async Task Another_persons_twin_another_diff_and_a_decided_twin_are_not_linked()
    {
        await using var shop = Shop();
        var a = await Propose(shop, "jordan");
        shop.Users.Roles["nora"] = ["support"];
        var other = await Propose(shop, "nora"); // the same change asked for by someone else: not this author's twin
        Assert.Equal(JsonValueKind.String, other.GetProperty("id").ValueKind);
        await Propose(shop, "jordan", amount: 21m); // another diff
        var cardA = await Get(shop, "priya", $"{P}/{a.GetProperty("id").GetGuid()}");
        Assert.Empty(Twins(cardA));
        Assert.Equal(JsonValueKind.Null, cardA.GetProperty("samePendingText").ValueKind);

        var b = await Propose(shop, "jordan");
        Assert.Single(Twins(await Get(shop, "priya", $"{P}/{a.GetProperty("id").GetGuid()}")));
        var withdraw = shop.Http(shop.Token("jordan"));
        withdraw.DefaultRequestHeaders.TryAddWithoutValidation("If-Match", "*");
        var gone = await withdraw.Send(HttpMethod.Post, $"{P}/{b.GetProperty("id").GetGuid()}/withdraw");
        Assert.Empty(Twins(gone.Body)); // a card that is not pending shows no twins
        Assert.Empty(Twins(await Get(shop, "priya", $"{P}/{a.GetProperty("id").GetGuid()}"))); // decided: gone at once
    }
}

/// <summary>An action whose reason is not part of its diff: the same order flagged for two reasons is the same change.</summary>
public sealed class FlagService(ShopDb db)
{
    [AgentAction("orders.flag", Description = "Flag an order for a closer look")]
    public async Task Flag(int orderId, string reason, CancellationToken ct)
    {
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        order.Status = "Flagged";
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>An action that only adds a row: two of them approved make two rows.</summary>
public sealed class CreditNoteService(ShopDb db)
{
    [AgentAction("notes.credit", Description = "Note a goodwill credit for an order")]
    public async Task Credit(int orderId, decimal amount, string reason, CancellationToken ct)
    {
        db.Refunds.Add(new Refund { OrderId = orderId, Amount = amount, Reason = reason });
        await db.SaveChangesAsync(ct);
    }
}
