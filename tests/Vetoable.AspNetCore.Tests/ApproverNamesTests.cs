using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0022: who may approve, by name, only from the Vetoable:Approvers list; "Approving applies it now".</summary>
public class ApproverNamesTests
{
    private const string P = "/vetoable/changesets";

    private sealed class Staff : IVetoablePeople
    {
        public Task<string?> NameAsync(Principal person, CancellationToken ct) =>
            Task.FromResult<string?>(person.Id switch { "priya" => "Priya", "marcus" => "Marcus", "jordan" => "Jordan", _ => null });
    }

    /// <summary>The default authorizer: approvers are the configured list (jordan, the author, is on it too).</summary>
    private static WebShop ListShop(bool autoApply = false) => new(b =>
    {
        b.Configuration["Vetoable:Approvers"] = "priya,marcus,jordan";
        b.Services.AddSingleton<IVetoablePeople, Staff>();
        b.Services.RemoveAll<IVetoableAuthorizer>();
        b.Services.AddSingleton<IVetoableAuthorizer>(sp => new DefaultVetoableAuthorizer(sp.GetService<IConfiguration>()));
    }, v => v.Options = new VetoableOptions { AutoApplyOnFinalApproval = autoApply });

    /// <summary>A refund (money) needs two.</summary>
    private static async Task<Guid> Propose(WebShop shop) =>
        (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 5m, reason = "late" } }))
        .Body.GetProperty("id").GetGuid();

    private static async Task<JsonElement> Get(WebShop shop, string who, string path) => (await shop.Http(shop.Token(who)).Send(HttpMethod.Get, path)).Body;

    private static string?[]? Names(JsonElement cs) =>
        cs.GetProperty("approverNames").ValueKind == JsonValueKind.Null ? null : cs.GetProperty("approverNames").EnumerateArray().Select(x => x.GetString()).ToArray();

    [Fact]
    public async Task From_the_approvers_list_the_card_names_who_may_still_approve()
    {
        await using var shop = ListShop();
        var id = await Propose(shop);
        var own = await Get(shop, "priya", $"{P}/{id}");
        Assert.Equal(["Marcus", "Priya"], Names(own)); // the author is not one of them; ordered by id
        Assert.Null(Names((await Get(shop, "priya", $"{P}?view=all")).GetProperty("items")[0])); // never in lists
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/reject", new { reason = "no" });
        Assert.Null(Names(await Get(shop, "priya", $"{P}/{id}"))); // decided: nobody approves it any more
    }

    [Fact]
    public async Task Nobody_is_named_whose_row_scope_would_refuse_their_approval()
    {
        await using var shop = new WebShop(b =>
        {
            b.Configuration["Vetoable:Approvers"] = "priya,marcus,jordan";
            b.Services.AddSingleton<IVetoablePeople, Staff>();
            b.Services.RemoveAll<IVetoableAuthorizer>();
            b.Services.AddSingleton<IVetoableAuthorizer>(sp => new DefaultVetoableAuthorizer(sp.GetService<IConfiguration>()));
        }, v => v.AddRowScope<Vetoable.EntityFrameworkCore.Tests.Order>(p => p.Id == "priya" ? o => o.Region == "QC" : o => true)); // order 1048 is ON's: not Priya's
        var id = await Propose(shop);
        Assert.Equal(["Marcus"], Names(await Get(shop, "marcus", $"{P}/{id}"))); // before: "Marcus, Priya" - by the right alone, and her approval is refused
    }

    [Fact]
    public async Task Nobody_is_named_whose_row_scope_hides_one_row_of_the_suggestion_while_they_see_the_others()
    {
        // The refund's order is visible to everyone; the new refund row is not Priya's (she sees refunds under 5). One hidden row is enough.
        await using var shop = new WebShop(b =>
        {
            b.Configuration["Vetoable:Approvers"] = "priya,marcus,jordan";
            b.Services.AddSingleton<IVetoablePeople, Staff>();
            b.Services.RemoveAll<IVetoableAuthorizer>();
            b.Services.AddSingleton<IVetoableAuthorizer>(sp => new DefaultVetoableAuthorizer(sp.GetService<IConfiguration>()));
        }, v => v.AddRowScope<Vetoable.EntityFrameworkCore.Tests.Refund>(p => p.Id == "priya" ? r => r.Amount < 5 : r => true));
        var id = await Propose(shop); // a refund of 5
        var card = await Get(shop, "marcus", $"{P}/{id}");
        Assert.Equal(["Marcus"], Names(card));
        Assert.Equal(2, card.GetProperty("changes").GetArrayLength()); // the order and the refund: she would see one of the two
        Assert.Equal(404, (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"{P}/{id}")).Status); // and so the suggestion is not hers to see or decide
    }

    [Fact]
    public async Task A_custom_authorizer_names_nobody()
    {
        await using var shop = new WebShop();
        var id = await Propose(shop);
        Assert.Equal(JsonValueKind.Null, (await Get(shop, "priya", $"{P}/{id}")).GetProperty("approverNames").ValueKind);
    }

    [Fact]
    public async Task Approving_applies_it_now_only_for_the_last_approval_with_auto_apply()
    {
        await using var shop = ListShop(autoApply: true);
        var id = await Propose(shop);
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        Assert.True((await Get(shop, "priya", $"{P}/{id}")).GetProperty("appliesOnApprove").GetBoolean());
        Assert.True((await Get(shop, "priya", $"{P}?view=all")).GetProperty("items")[0].GetProperty("appliesOnApprove").GetBoolean()); // lists too
        Assert.False((await Get(shop, "jordan", $"{P}/{id}")).GetProperty("appliesOnApprove").GetBoolean()); // the author may not approve
        Assert.False((await Get(shop, "marcus", $"{P}/{id}")).GetProperty("appliesOnApprove").GetBoolean()); // decided already
        await using var manual = ListShop(autoApply: false);
        var other = await Propose(manual);
        await manual.Http(manual.Token("marcus")).Send(HttpMethod.Post, $"{P}/{other}/approve", new { });
        Assert.False((await Get(manual, "priya", $"{P}/{other}")).GetProperty("appliesOnApprove").GetBoolean()); // approving leaves it to Apply
    }

    [Fact]
    public async Task Approving_applies_it_now_waits_for_the_last_of_two()
    {
        await using var shop = ListShop(autoApply: true);
        var cs = new { Id = await Propose(shop) };
        Assert.Equal(2, (await Get(shop, "priya", $"{P}/{cs.Id}")).GetProperty("requiredApprovals").GetInt32());
        Assert.False((await Get(shop, "priya", $"{P}/{cs.Id}")).GetProperty("appliesOnApprove").GetBoolean()); // one more after hers
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{cs.Id}/approve", new { });
        var now = await Get(shop, "priya", $"{P}/{cs.Id}");
        Assert.True(now.GetProperty("appliesOnApprove").GetBoolean());
        Assert.Equal(["Priya"], Names(now)); // Marcus decided
    }
}
