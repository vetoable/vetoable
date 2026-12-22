using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>An action that renames an order's customer: it writes a sensitive field (Order.Customer).</summary>
public sealed class RenameService(ShopDb db)
{
    [AgentAction("customers.rename", Description = "Rename the customer of an order")]
    public async Task Rename(int orderId, string name, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Customer = name;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// ADR 0016 §15: one rule for a field's value in anything people read. Every person-facing endpoint that returns a change
/// (card, list, record history and summary, audit, the answers of approve and apply) is searched for the sensitive values:
/// never there without the right, there with it.
/// </summary>
public class PersonFieldPolicyTests
{
    private const string Old = "laurence.lebihan@bon-app.example", New = "nora.quinn@bon-app.example";

    private static async Task<(WebShop Shop, string Id)> Renamed(Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null)
    {
        var shop = new WebShop(b =>
        {
            b.Services.AddScoped<RenameService>();
            b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ProposeAction("customers.rename"), p => p.RequireRole("support")));
            configure?.Invoke(b);
        }, v => v.AddActions<RenameService>());
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Customer, Old)));
        var call = shop.Services.GetRequiredService<Vetoable.ActionRegistry>().Call("customers.rename", new { orderId = 1048, name = New });
        var cs = await shop.Services.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("jordan"), InitiatorKind.Human);
        return (shop, cs.Id.ToString());
    }

    /// <summary>Every answer a person can get about the change, by name.</summary>
    private static async Task<List<(string Endpoint, string Body)>> EveryAnswer(WebShop shop, string id, string who)
    {
        var http = shop.Http(shop.Token(who));
        var answers = new List<(string, string)>();
        foreach (var url in new[]
                 {
                     $"/vetoable/changesets/{id}", "/vetoable/changesets", "/vetoable/changesets?record=Order:1048", "/vetoable/changesets?view=all",
                     "/vetoable/records/Order/history?key=1048", "/vetoable/records/Order/summary?key=1048", $"/vetoable/audit?changeSet={id}",
                 })
            answers.Add((url, (await http.Send(HttpMethod.Get, url)).Body.GetRawText()));
        // The shared stream (ADR 0017): every message this person gets about the log from its start, as sent.
        await using var stream = await SseReader.Ready(shop, who, lastEventId: "0");
        var head = await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditHeadAsync(default);
        await stream.EventsUntil(head);
        answers.Add(("/vetoable/events", stream.Raw));
        return answers;
    }

    private static async Task<List<(string Endpoint, string Body)>> Decide(WebShop shop, string id, string who)
    {
        var http = shop.Http(shop.Token(who));
        return
        [
            ("approve", (await http.Send(HttpMethod.Post, $"/vetoable/changesets/{id}/approve", new { })).Body.GetRawText()),
            ("apply", (await http.Send(HttpMethod.Post, $"/vetoable/changesets/{id}/apply")).Body.GetRawText()),
            .. await EveryAnswer(shop, id, who), // applied: the diff of the apply run
        ];
    }

    [Fact]
    public async Task Without_the_right_no_answer_holds_a_sensitive_value()
    {
        var (shop, id) = await Renamed();
        await using var _ = shop;
        var answers = (await EveryAnswer(shop, id, "priya")).Concat(await EveryAnswer(shop, id, "jordan")).Concat(await Decide(shop, id, "priya")).ToList();
        Assert.Equal(26, answers.Count);
        Assert.All(answers.Where(a => a.Endpoint == "/vetoable/events"), a => Assert.Contains(id, a.Body)); // the stream was heard, not empty
        Assert.Contains("\"status\":\"Applied\"", answers.Single(a => a.Endpoint == "apply").Body); // the applied diff was searched too
        Assert.All(answers, a => Assert.DoesNotContain("\"traceId\"", a.Body)); // answers, not problems
        foreach (var (endpoint, body) in answers)
        {
            Assert.DoesNotContain(Old, body);
            Assert.True(!body.Contains(New), $"{endpoint} shows the new value");
        }
        var field = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"/vetoable/changesets/{id}")).Body
            .GetProperty("changes")[0].GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field").GetString() == "Customer");
        Assert.Equal(("***", "***", "masked"), (field.GetProperty("before").GetString(), field.GetProperty("after").GetString(), field.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task With_the_right_the_card_list_and_history_show_it()
    {
        var (shop, id) = await Renamed(b => b.Configuration["Vetoable:SensitiveReaders"] = "priya");
        await using var _ = shop;
        var answers = await EveryAnswer(shop, id, "priya");
        foreach (var endpoint in new[] { $"/vetoable/changesets/{id}", "/vetoable/changesets", "/vetoable/records/Order/history?key=1048" })
        {
            var body = answers.Single(a => a.Endpoint == endpoint).Body;
            Assert.True(body.Contains(Old) && body.Contains(New), endpoint);
        }
        Assert.DoesNotContain(New, (await EveryAnswer(shop, id, "marcus")).Select(a => a.Body).Aggregate(string.Concat)); // only the reader
    }

    [Fact]
    public async Task A_sensitive_key_and_a_reference_to_it_are_sensitive_too()
    {
        var model = new SemanticModel(
        [
            new("Badge", null, false, // a composite key: Site is sensitive, so Code (the other half) reveals the key too
                [new("Site", SemanticType.String, null, true, IsKey: true, ReadOnly: false, Sensitive: true),
                 new("Code", SemanticType.String, null, true, IsKey: true, ReadOnly: false, Sensitive: false)], []),
            new("Visit", null, false,
                [new("Id", SemanticType.Integer, null, true, true, false, false), new("BadgeCode", SemanticType.String, null, true, false, false, false),
                 new("Note", SemanticType.String, null, false, false, false, false)],
                [new("Badge", "Badge", RelationshipKind.One, ["BadgeCode"])]),
        ], [], "h");
        var closed = new PersonFieldPolicy(new Vetoable.EntityFrameworkCore.Tests.AllowAll(), Principal.Human("priya"), model);
        Assert.True(closed.IsSensitive("Badge", "Code"));
        Assert.True(closed.IsSensitive("Visit", "BadgeCode"));
        Assert.False(closed.IsSensitive("Visit", "Note"));
        var badge = new PersonEntityChange("Badge", "B-77", ChangeKind.Modified, [new("Code", "B-77", "B-78", null, "Code", "text", null, null)]);
        var shown = await closed.ShowAsync(badge, default);
        Assert.Equal(("***", "***", "***"), (shown.Key, shown.Fields[0].Before, shown.Fields[0].After));
        var created = await closed.ShowAsync(badge with { Key = "+1", NotARecordYet = true }, default);
        Assert.Equal("+1", created.Key); // a placeholder names no data
        var phone = await closed.ShowAsync(badge with { Key = "+1 555 0100" }, default); // a real key that starts with "+": data, masked like any key (before: shown)
        Assert.Equal("***", phone.Key);

        var at = DateTimeOffset.UtcNow;
        var cs = new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("badges.renew", "s", "{}"), Diff = Diff.Empty, Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = at, ExpiresAtUtc = at,
        };
        var rows = new List<EntityChange> { new("Badge", "B-77", ChangeKind.Modified, []) };
        var sources = new PersonCard.Sources(null, model, null);
        Assert.EndsWith("Badge ***", PersonCard.Title(cs, rows, sources, null, new HashSet<string> { "Badge" }));
        Assert.EndsWith("Badge B-77", PersonCard.Title(cs, rows, sources, null, new HashSet<string>())); // a reader of the key
    }
}
