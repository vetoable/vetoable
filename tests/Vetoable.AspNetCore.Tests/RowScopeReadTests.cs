using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>An action that changes two orders at once: the partial overlap of a row scope.</summary>
public sealed class TwoOrders(ShopDb db)
{
    [AgentAction("orders.hold_two", Description = "Put two orders on hold")]
    public async Task Hold(int first, int second, CancellationToken ct)
    {
        foreach (var o in await db.Orders.Where(o => o.Id == first || o.Id == second).ToListAsync(ct)) o.Status = "OnHold";
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Actions that only create rows: the commonest suggestion of a multi-tenant host.</summary>
public sealed class Creators(ShopDb db)
{
    [AgentAction("orders.open", Description = "Open a new order")]
    public async Task Open(int orderId, string region, CancellationToken ct)
    {
        db.Orders.Add(new Order { Id = orderId, Customer = "Newco", Region = region, Paid = 10m });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("refunds.note", Description = "Note a refund on an order")]
    public async Task Note(int orderId, CancellationToken ct)
    {
        db.Refunds.Add(new Refund { OrderId = orderId, Amount = 1m, Reason = "note" });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// ADR 0006 and who-can-do-what: a row scope is for reading as well as for deciding. Priya may approve but her scope is the ON
/// region; order 2000 is in QC. Whoever may not see every row of a suggestion does not see it: not its card, its diff, its title,
/// its reasons, its audit, its events, its questions. (ABP trial, 18.12.2026: host staff read a tenant's diff.)
/// </summary>
public class RowScopeReadTests
{
    private const string P = "/vetoable/changesets";

    private static WebShop Shop(ExplainModel? model = null)
    {
        var shop = new WebShop(b =>
        {
            b.Configuration["Vetoable:ReviewRecordViewers"] = "priya,marcus";
            b.Services.AddScoped<TwoOrders>();
            b.Services.AddScoped<Creators>();
            b.Services.AddAuthorization(o =>
            {
                o.AddPolicy(VetoablePolicies.ProposeAction("orders.hold_two"), p => p.RequireRole("support"));
                o.AddPolicy(VetoablePolicies.ProposeAction("orders.open"), p => p.RequireRole("support"));
                o.AddPolicy(VetoablePolicies.ProposeAction("refunds.note"), p => p.RequireRole("support"));
            });
            if (model is not null) b.Services.AddSingleton<IChatClient>(model);
        }, v => v.AddActions<TwoOrders>().AddActions<Creators>().AddRowScope<Order>(p => p.Id switch { "priya" or "jordan" => o => o.Region == "ON", _ => o => true })
            .AddRowScope<Refund, Order>(r => r.Order));
        shop.Users.Roles["sam"] = ["support"];
        shop.Query(db => { db.Orders.Add(new Order { Id = 2000, Customer = "Zed Zebra", Region = "QC", Paid = 100m }); return db.SaveChanges(); });
        return shop;
    }

    private static async Task<Guid> Propose(WebShop shop, string who, string action, object args)
    {
        var (status, body, _) = await shop.Http(shop.Token(who)).Send(HttpMethod.Post, P, new { action, arguments = args });
        Assert.Equal(201, status);
        return body.GetProperty("id").GetGuid();
    }

    private static Task<Guid> Refund(WebShop shop, int order) => Propose(shop, "sam", "refunds.issue", new { orderId = order, amount = 20, reason = "late" });

    private static Task<(int Status, JsonElement Body, string? ETag)> Get(WebShop shop, string who, string path) => shop.Http(shop.Token(who)).Send(HttpMethod.Get, path);

    private static IEnumerable<Guid> Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid());

    [Fact]
    public async Task The_list_the_card_and_the_audit_of_a_suggestion_outside_the_scope_read_like_a_missing_one()
    {
        await using var shop = Shop();
        var (hidden, partial, visible) = (await Refund(shop, 2000), await Propose(shop, "sam", "orders.hold_two", new { first = 1048, second = 2000 }), await Refund(shop, 1048));
        foreach (var view in new[] { "all", "waiting-for-me", "mine" })
        {
            var page = (await Get(shop, "priya", $"{P}?view={view}")).Body;
            Assert.DoesNotContain(hidden, Ids(page)); // zero rows in her scope
            Assert.DoesNotContain(partial, Ids(page)); // one row in, one out: she could not approve it, so it is not hers to read
            Assert.DoesNotContain("2000", page.GetRawText());
            Assert.DoesNotContain("Zed", page.GetRawText());
        }
        Assert.Equal([visible], Ids((await Get(shop, "priya", $"{P}?view=waiting-for-me")).Body));
        Assert.Contains(hidden, Ids((await Get(shop, "marcus", $"{P}?view=waiting-for-me")).Body)); // the control: it is there for someone with the rows
        foreach (var id in new[] { hidden, partial })
        {
            Assert.Equal(404, (await Get(shop, "priya", $"{P}/{id}")).Status);
            Assert.Equal(200, (await Get(shop, "marcus", $"{P}/{id}")).Status);
            Assert.Equal(404, (await Get(shop, "priya", $"/vetoable/audit?changeSet={id}")).Status);
            Assert.Equal(200, (await Get(shop, "marcus", $"/vetoable/audit?changeSet={id}")).Status);
            Assert.Equal(404, (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { })).Status);
        }
        Assert.Equal(200, (await Get(shop, "priya", $"{P}/{visible}")).Status);
        Assert.Equal(0, (await Get(shop, "priya", $"{P}?record=Order:2000")).Body.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task The_events_stream_does_not_carry_a_suggestion_outside_the_scope()
    {
        await using var shop = Shop();
        var (hidden, partial, visible) = (await Refund(shop, 2000), await Propose(shop, "sam", "orders.hold_two", new { first = 1048, second = 2000 }), await Refund(shop, 1048));
        await using var priya = await SseReader.Ready(shop, "priya", lastEventId: "0");
        await using var marcus = await SseReader.Ready(shop, "marcus", lastEventId: "0");
        foreach (var (reader, id) in new[] { (priya, visible), (marcus, partial) })
            while (!(await reader.NextEvent()).Data!.Contains(id.ToString())) { }
        Assert.DoesNotContain(hidden.ToString(), priya.Raw);
        Assert.DoesNotContain(partial.ToString(), priya.Raw);
        Assert.Contains(hidden.ToString(), marcus.Raw);
    }

    [Fact]
    public async Task A_question_about_a_suggestion_outside_the_scope_is_not_found_and_reads_nothing()
    {
        var model = new ExplainModel();
        await using var shop = Shop(model);
        var (hidden, partial) = (await Refund(shop, 2000), await Propose(shop, "sam", "orders.hold_two", new { first = 1048, second = 2000 }));
        foreach (var id in new[] { hidden, partial })
        {
            Assert.Equal(404, (await QuestionKit.Ask(shop, "priya", id, "who is the customer?")).Status);
            Assert.Equal(404, (await Get(shop, "priya", $"{P}/{id}/questions")).Status);
        }
        Assert.Empty(model.Calls); // the model was never asked
    }

    [Fact]
    public async Task The_review_record_gives_no_reason_for_a_suggestion_outside_the_scope()
    {
        await using var shop = Shop();
        await using var agent = await shop.Mcp(shop.Token("sam", actor: "agent:refunds"));
        async Task<Guid> ByAgent(int order) => Guid.Parse(JsonDocument.Parse(WebShop.Text(await agent.CallToolAsync("refunds_issue",
            new Dictionary<string, object?> { ["orderId"] = order, ["amount"] = 20, ["reason"] = "late" }))).RootElement.GetProperty("changeSetId").GetString()!);
        var (hidden, visible) = (await ByAgent(2000), await ByAgent(1048));
        foreach (var (id, why) in new[] { (hidden, "hopeless QC order"), (visible, "hopeless ON order") })
            Assert.Equal(200, (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{id}/reject", new { reason = why })).Status);
        var marcus = (await Get(shop, "marcus", "/vetoable/review-record")).Body.GetRawText();
        Assert.Contains("hopeless QC order", marcus); // the control
        Assert.Contains("Order 2000", marcus);
        var priya = (await Get(shop, "priya", "/vetoable/review-record")).Body.GetRawText();
        Assert.Contains("hopeless ON order", priya); // her own rows: still hers
        Assert.DoesNotContain("hopeless QC order", priya);
        Assert.DoesNotContain("2000", priya);
    }

    [Fact]
    public async Task An_agents_status_of_its_own_change_hides_a_row_its_user_no_longer_sees()
    {
        await using var shop = Shop();
        await using var agent = await shop.Mcp(shop.Token("jordan", actor: "agent:refunds"));
        var proposed = JsonDocument.Parse(WebShop.Text(await agent.CallToolAsync("refunds_issue",
            new Dictionary<string, object?> { ["orderId"] = 1048, ["amount"] = 20, ["reason"] = "late" }))).RootElement;
        var id = proposed.GetProperty("changeSetId").GetString()!;
        async Task<string> Status() => WebShop.Text(await agent.CallToolAsync("vetoable_changeset_status", new Dictionary<string, object?> { ["changeSetId"] = id }));
        static string[] Entities(string status) => JsonDocument.Parse(status).RootElement.GetProperty("diff").GetProperty("changes").EnumerateArray()
            .Select(c => c.GetProperty("entity").GetString()!).ToArray();
        Assert.Contains("Order", Entities(await Status())); // inside his scope: the diff as proposed
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Region, "QC"))); // the order moves out of Jordan's region
        var after = await Status();
        Assert.DoesNotContain("Order", Entities(after));
        Assert.True(JsonDocument.Parse(after).RootElement.GetProperty("diff").GetProperty("hasChangesYouCannotSee").GetBoolean());
    }

    [Fact]
    public async Task The_author_whose_scope_moved_gets_the_card_without_the_row_it_cannot_see_now()
    {
        await using var shop = Shop();
        var id = await Propose(shop, "jordan", "refunds.issue", new { orderId = 1048, amount = 20, reason = "late" });
        Assert.Contains("1048", (await Get(shop, "jordan", $"{P}/{id}")).Body.GetRawText());
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Region, "QC")));
        var card = (await Get(shop, "jordan", $"{P}/{id}")).Body;
        Assert.True(card.GetProperty("hasChangesYouCannotSee").GetBoolean());
        Assert.DoesNotContain("1048", card.GetProperty("title").GetString());
        Assert.DoesNotContain(card.GetProperty("changes").EnumerateArray(), c => c.GetProperty("entity").GetString() == "Order");
        var listed = (await Get(shop, "jordan", $"{P}?view=mine")).Body.GetProperty("items")[0];
        Assert.DoesNotContain(listed.GetProperty("changes").EnumerateArray(), c => c.GetProperty("entity").GetString() == "Order");
        Assert.DoesNotContain("1048", listed.GetProperty("title").GetString());
    }
    private static async Task<(Guid Hidden, Guid Via, Guid InScope, Guid Visible)> Creates(WebShop shop) => (
        await Propose(shop, "sam", "orders.open", new { orderId = 3000, region = "QC" }), // creates a row in another region
        await Propose(shop, "sam", "refunds.note", new { orderId = 2000 }), // creates a row whose parent is in another region
        await Propose(shop, "sam", "orders.open", new { orderId = 3001, region = "ON" }), // in her scope: the control
        await Refund(shop, 1048));

    [Fact]
    public async Task A_suggestion_that_only_creates_rows_outside_the_scope_is_not_read_before_or_after_apply()
    {
        await using var shop = Shop();
        var (hidden, via, inScope, visible) = await Creates(shop);
        async Task Check(string when)
        {
            var page = (await Get(shop, "priya", $"{P}?view=all&limit=100&status=Pending,Approved,Applied")).Body;
            Assert.DoesNotContain(hidden, Ids(page));
            Assert.DoesNotContain(via, Ids(page));
            Assert.Contains(inScope, Ids(page)); // the control: a person in scope sees a create
            Assert.Contains(visible, Ids(page));
            // The hidden order's number as a value of its own: "3000" inside a time ("59.300043") or an id is not a leak.
            Assert.DoesNotMatch(@"(?<![\w.\-])3000(?![\w\-])", page.GetRawText());
            foreach (var id in new[] { hidden, via })
            {
                Assert.Equal(404, (await Get(shop, "priya", $"{P}/{id}")).Status);
                Assert.Equal(404, (await Get(shop, "priya", $"/vetoable/audit?changeSet={id}")).Status);
                Assert.Equal(200, (await Get(shop, "marcus", $"{P}/{id}")).Status);
            }
            var card = (await Get(shop, "priya", $"{P}/{inScope}")).Body;
            Assert.Equal(200, (await Get(shop, "priya", $"{P}/{inScope}")).Status);
            Assert.Contains("3001", card.GetRawText());
            await using var sse = await SseReader.Ready(shop, "priya", lastEventId: "0");
            while (!(await sse.NextEvent()).Data!.Contains(visible.ToString())) { }
            Assert.DoesNotContain(hidden.ToString(), sse.Raw);
            Assert.DoesNotContain(via.ToString(), sse.Raw);
            Assert.Contains(inScope.ToString(), sse.Raw);
        }
        await Check("before apply");
        foreach (var id in new[] { hidden, via, inScope })
        {
            Assert.Equal(200, (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { })).Status);
            Assert.Equal(200, (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{id}/apply")).Status);
        }
        await Check("after apply"); // the real keys of the created rows are tested
    }

    [Fact]
    public async Task The_record_badge_and_history_carry_only_suggestions_the_person_may_see()
    {
        await using var shop = Shop();
        var (partial, visible) = (await Propose(shop, "sam", "orders.hold_two", new { first = 1048, second = 2000 }), await Refund(shop, 1048));
        var history = (await Get(shop, "priya", "/vetoable/records/Order/history?key=1048")).Body;
        Assert.Equal([visible], Ids2(history));
        Assert.DoesNotContain(partial, Ids2(history));
        Assert.Equal(1, (await Get(shop, "priya", "/vetoable/records/Order/summary?key=1048")).Body.GetProperty("waiting").GetInt32());
        Assert.Equal(2, (await Get(shop, "marcus", "/vetoable/records/Order/summary?key=1048")).Body.GetProperty("waiting").GetInt32()); // the control
        Assert.Equal(404, (await Get(shop, "priya", "/vetoable/records/Order/summary?key=2000")).Status); // the row itself is outside her scope
    }

    private static IEnumerable<Guid> Ids2(JsonElement history) => history.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("change").GetProperty("id").GetGuid());

    [Fact]
    public async Task A_resumed_stream_with_Last_Event_ID_skips_what_the_person_may_not_see()
    {
        await using var shop = Shop();
        var first = await Refund(shop, 1048);
        string lastId;
        await using (var one = await SseReader.Ready(shop, "priya", lastEventId: "0"))
        {
            while (!(await one.NextEvent()).Data!.Contains(first.ToString())) { }
            lastId = one.LastId!;
        }
        var (hidden, partial, visible) = (await Refund(shop, 2000), await Propose(shop, "sam", "orders.hold_two", new { first = 1048, second = 2000 }), await Refund(shop, 1048));
        await using var priya = await SseReader.Ready(shop, "priya", lastEventId: lastId);
        while (!(await priya.NextEvent()).Data!.Contains(visible.ToString())) { }
        Assert.DoesNotContain(hidden.ToString(), priya.Raw);
        Assert.DoesNotContain(partial.ToString(), priya.Raw);
    }

    [Fact]
    public async Task A_take_back_of_a_suggestion_outside_the_scope_is_not_read_either()
    {
        await using var shop = Shop();
        var original = await Propose(shop, "sam", "vetoable.update_fields", new { entity = "Order", key = "2000", fields = new { Status = "Lost" } });
        var marcus = shop.Http(shop.Token("marcus"));
        Assert.Equal(200, (await marcus.Send(HttpMethod.Post, $"{P}/{original}/approve", new { })).Status);
        Assert.Equal(200, (await marcus.Send(HttpMethod.Post, $"{P}/{original}/apply")).Status);
        var (status, revert, _) = await marcus.Send(HttpMethod.Post, $"{P}/{original}/revert");
        Assert.Equal(200, status);
        var id = revert.GetProperty("id").GetGuid();
        Assert.Contains("2000", (await Get(shop, "marcus", $"{P}/{id}")).Body.GetProperty("title").GetString()); // the control
        Assert.Equal(404, (await Get(shop, "priya", $"{P}/{id}")).Status);
        Assert.Equal(404, (await Get(shop, "priya", $"{P}/{original}")).Status);
        var listed = (await Get(shop, "priya", $"{P}?view=all&limit=100")).Body.GetRawText();
        Assert.DoesNotContain("2000", listed);
    }

    [Fact]
    public async Task A_cursor_never_carries_the_id_or_time_of_a_suggestion_the_reader_may_not_see()
    {
        await using var shop = Shop();
        var visible = await Refund(shop, 1048);
        var hidden = new List<Guid>();
        for (var i = 0; i < 12; i++) hidden.Add(await Refund(shop, 2000)); // newer than the visible one: a hidden run longer than the passes
        var seen = new List<Guid>();
        string? cursor = null;
        for (var page = 0; page < 20; page++)
        {
            var body = (await Get(shop, "priya", $"{P}?view=all&limit=1" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}"))).Body;
            seen.AddRange(Ids(body));
            cursor = body.GetProperty("next").GetString();
            if (cursor is null) break;
            var plain = System.Text.Encoding.ASCII.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(cursor.StartsWith("p.") ? "" : cursor));
            foreach (var h in hidden) Assert.DoesNotContain(h.ToString("N"), plain);
        }
        Assert.Equal([visible], seen); // the list went on past the hidden run to the end
    }
    /// <summary>Only <see cref="IRowScopeCheck.CanSeeRowAsync"/> is written: the rest must derive from it and fail closed.</summary>
    private sealed class OnlyRows(bool answer) : IRowScopeCheck
    {
        public Task<bool> CanSeeChangedRowsAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) => Task.FromResult(answer);
        public Task<bool> CanSeeRowAsync(Principal person, RecordRef record, CancellationToken ct) => Task.FromResult(answer);
    }

    [Fact]
    public async Task A_hosts_own_check_that_writes_only_CanSeeRow_decides_a_change_by_it_and_an_unknown_entity_is_not_visible()
    {
        var change = new EntityChange("Order", "1048", ChangeKind.Modified, []);
        Assert.False(await ((IRowScopeCheck)new OnlyRows(false)).CanSeeChangeAsync(Principal.Human("priya"), change, default));
        Assert.True(await ((IRowScopeCheck)new OnlyRows(true)).CanSeeChangeAsync(Principal.Human("priya"), change, default));
        await using var shop = Shop();
        var rows = shop.Services.GetRequiredService<IRowScopeCheck>();
        var priya = Principal.Human("priya");
        Assert.True(await rows.CanSeeRowAsync(priya, new RecordRef("Order", "1048"), default));
        Assert.False(await rows.CanSeeRowAsync(priya, new RecordRef("Order", "2000"), default));
        Assert.False(await rows.CanSeeRowAsync(priya, new RecordRef("Nobody", "1"), default)); // not an entity of the model: not visible
        Assert.False(await rows.CanSeeRowAsync(priya, new RecordRef("Order", "not-a-number"), default)); // not a key: not visible
        Assert.False(await rows.CanSeeChangeAsync(priya, new EntityChange("Nobody", "1", ChangeKind.Modified, []), default));
        Assert.False(await rows.CanSeeChangeAsync(priya, new EntityChange("Nobody", "+1", ChangeKind.Added, []), default));
        Assert.False(await rows.CanSeeChangeAsync(priya, new EntityChange("Order", "x", ChangeKind.Modified, []), default));
    }
}
