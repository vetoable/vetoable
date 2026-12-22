using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Vetoable.AspNetCore.Tests;

/// <summary>A row scope that hides some records from some people (the shop's real check stays underneath).</summary>
public sealed class HiddenRows(IRowScopeCheck inner) : IRowScopeCheck
{
    public HashSet<(string Person, string Record)> Hidden { get; } = [];
    public Task<bool> CanSeeChangedRowsAsync(Principal approver, ChangeSet cs, CancellationToken ct) => inner.CanSeeChangedRowsAsync(approver, cs, ct);
    public async Task<bool> CanSeeRowAsync(Principal person, RecordRef record, CancellationToken ct) =>
        !Hidden.Contains((person.Id, record.ToString())) && await inner.CanSeeRowAsync(person, record, ct);
}

/// <summary>ADR 0016 §1-2 (design window 5): the record badge, its history and the record filter; only what the person may see.</summary>
public class RecordTests
{
    private const string P = "/vetoable/changesets";

    private static WebShop Shop() => new(b => b.Services.Replace(ServiceDescriptor.Singleton<IRowScopeCheck>(sp =>
        new HiddenRows(new Vetoable.EntityFrameworkCore.EfRowScopeCheck<Vetoable.EntityFrameworkCore.Tests.ShopDb>(
            sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<Vetoable.EntityFrameworkCore.RowScopes>())))));

    private static async Task<Guid> Propose(WebShop shop, string who, decimal amount) =>
        (await shop.Http(shop.Token(who)).Send(HttpMethod.Post, P, new { action = "refunds.issue", arguments = new { orderId = 1048, amount, reason = "late" } }))
        .Body.GetProperty("id").GetGuid();

    private static Task<(int Status, JsonElement Body, string? ETag)> Get(WebShop shop, string who, string path) => shop.Http(shop.Token(who)).Send(HttpMethod.Get, path);

    [Fact]
    public async Task The_badge_counts_waiting_and_approved_changes_on_the_record_and_names_the_newest()
    {
        await using var shop = Shop();
        var (a, b, c) = (await Propose(shop, "jordan", 1), await Propose(shop, "jordan", 2), await Propose(shop, "jordan", 3));
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{a}/approve", new { });
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{a}/approve", new { }); // approved, not applied (no auto-apply)
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{b}/reject", new { reason = "no" });
        var (status, badge, _) = await Get(shop, "priya", "/vetoable/records/Order/summary?key=1048");
        Assert.Equal(200, status);
        Assert.Equal((1, 1), (badge.GetProperty("waiting").GetInt32(), badge.GetProperty("approved").GetInt32()));
        Assert.Equal(c, badge.GetProperty("lastChangeId").GetGuid());
        Assert.Equal(("Order", "1048"), (badge.GetProperty("entity").GetString(), badge.GetProperty("key").GetString()));
        var empty = (await Get(shop, "priya", "/vetoable/records/Order/summary?key=1049")).Body;
        Assert.Equal(0, empty.GetProperty("waiting").GetInt32());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("lastChangeId").ValueKind);
    }

    [Fact]
    public async Task Past_what_one_answer_counts_the_badge_says_its_counts_are_a_floor()
    {
        await using var shop = Shop();
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var at = DateTimeOffset.UtcNow;
        async Task Add(int i)
        {
            var cs = new ChangeSet
            {
                Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
                Action = new ActionCall("refunds.issue", "sig", "{}"), Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = at.AddTicks(i), ExpiresAtUtc = at.AddDays(1),
                Diff = new Diff([new EntityChange("Order", "1048", ChangeKind.Modified, [new FieldChange("Status", "a", "b")])], []),
            };
            await store.InsertAsync(cs, new AuditDraft(cs.Id, "Proposed", "jordan", at, "{}"), [], default);
        }
        for (var i = 0; i < RecordEndpoints.SummaryPage; i++) await Add(i);
        var exactly = (await Get(shop, "priya", "/vetoable/records/Order/summary?key=1048")).Body;
        Assert.Equal((100, false), (exactly.GetProperty("waiting").GetInt32(), exactly.GetProperty("capped").GetBoolean()));
        await Add(RecordEndpoints.SummaryPage);
        var more = (await Get(shop, "priya", "/vetoable/records/Order/summary?key=1048")).Body;
        Assert.Equal((100, true), (more.GetProperty("waiting").GetInt32(), more.GetProperty("capped").GetBoolean())); // 101: "100 or more"
        Assert.Equal(400, (await Get(shop, "priya", "/vetoable/records/Order/summary")).Status);
    }

    [Fact]
    public async Task The_badge_counts_only_the_changes_this_person_may_see()
    {
        await using var shop = Shop();
        shop.Users.Roles["sara"] = ["support"]; // reads orders, approves nothing: sees only what she asked for
        await Propose(shop, "jordan", 1);
        await Propose(shop, "jordan", 2);
        var mine = await Propose(shop, "sara", 3);
        var sara = (await Get(shop, "sara", "/vetoable/records/Order/summary?key=1048")).Body;
        Assert.Equal(1, sara.GetProperty("waiting").GetInt32());
        Assert.Equal(mine, sara.GetProperty("lastChangeId").GetGuid());
        Assert.Equal(3, (await Get(shop, "priya", "/vetoable/records/Order/summary?key=1048")).Body.GetProperty("waiting").GetInt32());
        var (_, history, _) = await Get(shop, "sara", "/vetoable/records/Order/history?key=1048");
        Assert.Equal([mine], history.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("change").GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task A_record_the_person_may_not_read_is_404_and_an_empty_list_entity_or_row()
    {
        await using var shop = Shop();
        await Propose(shop, "jordan", 1);
        Assert.Equal(404, (await Get(shop, "bob", "/vetoable/records/Order/summary?key=1048")).Status); // may not read Order
        Assert.Equal("not-found", (await Get(shop, "bob", "/vetoable/records/Order/history?key=1048")).Body.GetProperty("code").GetString());
        ((HiddenRows)shop.Services.GetRequiredService<IRowScopeCheck>()).Hidden.Add(("priya", "Order:1048"));
        Assert.Equal(404, (await Get(shop, "priya", "/vetoable/records/Order/summary?key=1048")).Status); // the row is outside her scope
        Assert.Equal(404, (await Get(shop, "priya", "/vetoable/records/Order/history?key=1048")).Status);
        var page = (await Get(shop, "priya", $"{P}?record=Order:1048")).Body;
        Assert.Empty(page.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
        Assert.Single((await Get(shop, "marcus", $"{P}?record=Order:1048")).Body.GetProperty("items").EnumerateArray());
        Assert.Equal(401, (await shop.Http(null).Send(HttpMethod.Get, "/vetoable/records/Order/summary?key=1048")).Status);
    }

    [Fact]
    public async Task History_is_the_records_changes_newest_first_each_with_its_audit_chain_in_pages()
    {
        await using var shop = Shop();
        var ids = new List<Guid>();
        for (var i = 1; i <= 3; i++) ids.Add(await Propose(shop, "jordan", i));
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{ids[0]}/reject", new { reason = "no" });
        var (_, first, _) = await Get(shop, "priya", "/vetoable/records/Order/history?key=1048&limit=2");
        var items = first.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([ids[2], ids[1]], items.Select(i => i.GetProperty("change").GetProperty("id").GetGuid()));
        var next = first.GetProperty("next").GetString()!;
        var (_, second, _) = await Get(shop, "priya", $"/vetoable/records/Order/history?key=1048&limit=2&cursor={Uri.EscapeDataString(next)}");
        var last = Assert.Single(second.GetProperty("items").EnumerateArray());
        Assert.Equal(ids[0], last.GetProperty("change").GetProperty("id").GetGuid());
        Assert.Equal(["Proposed", "Rejected"], last.GetProperty("audit").EnumerateArray().Select(e => e.GetProperty("event").GetString()));
        var chain = last.GetProperty("audit").EnumerateArray().Select(e => new AuditEntry(e.GetProperty("seq").GetInt64(), e.GetProperty("changeSetId").GetGuid(),
            e.GetProperty("event").GetString()!, e.GetProperty("actor").GetString()!, e.GetProperty("atUtc").GetDateTimeOffset(), e.GetProperty("payloadJson").GetString()!,
            e.GetProperty("prevHash").GetString()!, e.GetProperty("hash").GetString()!) { HashVersion = e.GetProperty("hashVersion").GetInt32() }).ToList();
        Assert.All(chain, e => Assert.Equal(2, e.HashVersion)); // each entry says by which rule its hash was taken (ADR 0029)
        Assert.Null(AuditChain.FindBreak(chain)); // anyone can recompute the chain from what the API gives
        Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
        Assert.Equal(400, (await Get(shop, "priya", "/vetoable/records/Order/history?key=1048&cursor=nope")).Status);
    }

    [Fact]
    public async Task An_applied_change_is_found_by_the_real_key_of_the_row_it_created_and_the_list_filters_by_record()
    {
        await using var shop = Shop();
        var id = await Propose(shop, "jordan", 5);
        await Propose(shop, "jordan", 6);
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        Assert.Equal(200, (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{id}/apply")).Status);
        var refund = shop.Query(db => db.Refunds.Single().Id);
        var (_, history, _) = await Get(shop, "priya", $"/vetoable/records/Refund/history?key={refund}");
        Assert.Equal([id], history.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("change").GetProperty("id").GetGuid()));
        var list = (await Get(shop, "priya", $"{P}?record=Refund:{refund}&status=Applied")).Body.GetProperty("items");
        Assert.Equal([id], list.EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(2, (await Get(shop, "priya", $"{P}?record=Order:1048&status=Pending,Applied")).Body.GetProperty("items").GetArrayLength());
        Assert.Equal(400, (await Get(shop, "priya", $"{P}?record=Order")).Status);
    }
}

/// <summary>Review E2-2: any key goes through the real route - a "/", a space, an escaped comma, a "%".</summary>
public class RecordKeyRouteTests
{
    [Theory]
    [InlineData("x/y z,admin")] [InlineData(@"a\,b,c")] [InlineData("100%,é ü")] [InlineData("..,%2F")]
    public async Task A_key_with_any_characters_reaches_its_record(string key)
    {
        await using var shop = new WebShop();
        var at = DateTimeOffset.UtcNow;
        var cs = new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("refunds.issue", "sig", "{}"), Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = at, ExpiresAtUtc = at.AddDays(1),
            Diff = new Diff([new EntityChange("UserRole", key, ChangeKind.Added, [new FieldChange("Role", null, "x")])], []),
        };
        await shop.Services.GetRequiredService<IChangeSetStore>().InsertAsync(cs, new AuditDraft(cs.Id, "Proposed", "jordan", at, "{}"), [], default);
        var http = shop.Http(shop.Token("priya"));
        var (status, badge, _) = await http.Send(HttpMethod.Get, $"/vetoable/records/UserRole/summary?key={Uri.EscapeDataString(key)}");
        Assert.Equal(200, status);
        Assert.Equal(key, badge.GetProperty("key").GetString());
        Assert.Equal(cs.Id, badge.GetProperty("lastChangeId").GetGuid());
        var (_, history, _) = await http.Send(HttpMethod.Get, $"/vetoable/records/UserRole/history?key={Uri.EscapeDataString(key)}");
        Assert.Single(history.GetProperty("items").EnumerateArray());
        var (_, list, _) = await http.Send(HttpMethod.Get, $"/vetoable/changesets?record={Uri.EscapeDataString("UserRole:" + key)}");
        Assert.Single(list.GetProperty("items").EnumerateArray());
    }
}
