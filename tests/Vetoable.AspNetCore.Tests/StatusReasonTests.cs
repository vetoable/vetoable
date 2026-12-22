using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §19 (QA pass 6, P18): what the system decided is a statusReason with a code, never a person's reason.</summary>
public class StatusReasonTests
{
    private const string P = "/vetoable/changesets";

    [Fact]
    public async Task A_change_gone_stale_says_the_data_moved_while_it_waited_and_a_rejection_has_no_system_reason()
    {
        await using var shop = new WebShop();
        var stale = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P,
            new { action = "vetoable.update_fields", arguments = new { entity = "Order", key = "1048", fields = new { Status = "Lost" } } })).Body.GetProperty("id").GetGuid();
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Status, "Moved"))); // before anyone approves
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{stale}/approve", new { });
        var after = (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{stale}/apply")).Body;
        Assert.Equal("Stale", after.GetProperty("status").GetString());
        var why = after.GetProperty("statusReason");
        Assert.Equal(("data-changed", "The data changed while this waited, so nothing was applied: Order #1048 Status was Delivered at proposal, now Moved. Ask for it again to apply it to the data as it is now."),
            (why.GetProperty("code").GetString(), why.GetProperty("text").GetString())); // the first difference (ADR 0021 §4)
        Assert.DoesNotContain("since approval", after.GetRawText());

        var rejected = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P,
            new { action = "vetoable.update_fields", arguments = new { entity = "Order", key = "1048", fields = new { Status = "Gone" } } })).Body.GetProperty("id").GetGuid();
        var no = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{rejected}/reject", new { reason = "Not this one" })).Body;
        Assert.Equal(JsonValueKind.Null, no.GetProperty("statusReason").ValueKind); // the rejecter's words are in decisions
        Assert.Equal("Not this one", no.GetProperty("decisions")[0].GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData(ChangeSetStatus.Stale, "Data changed since approval; propose again.", "data-changed")] // an older stored wording reads right
    [InlineData(ChangeSetStatus.Stale, StatusReasons.CodeChanged, "code-changed")]
    [InlineData(ChangeSetStatus.Expired, StatusReasons.Expired, "expired")]
    [InlineData(ChangeSetStatus.Expired, StatusReasons.TooOld, "too-old")]
    [InlineData(ChangeSetStatus.Failed, StatusReasons.AuthorLostRight, "no-permission")]
    [InlineData(ChangeSetStatus.Failed, "marcus, who approved it, no longer has the right to, so nothing was applied.", "no-permission")]
    [InlineData(ChangeSetStatus.Failed, "Gave up after 5 attempts. Timeout", "gave-up")]
    [InlineData(ChangeSetStatus.Failed, "Order 1048 was $100.00; $99.00 is already refunded.", "refused")]
    [InlineData(ChangeSetStatus.Reverted, "Taken back by x.", "taken-back")]
    [InlineData(ChangeSetStatus.Approved, "Busy, retrying", "retrying")]
    [InlineData(ChangeSetStatus.Approved, "This is being applied right now, so nothing was started a second time. If it still says approved in about 2 minutes, press Apply again.", "being-applied")]
    public void Each_system_outcome_has_its_code(ChangeSetStatus status, string stored, string code)
    {
        var at = DateTimeOffset.UtcNow;
        var cs = new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = status, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human, StatusReason = stored,
            Action = new ActionCall("x", "s", "{}"), Diff = Diff.Empty, Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = at, ExpiresAtUtc = at,
        };
        Assert.Equal(code, StatusReasons.Of(cs)!.Value.Code);
        if (code == "data-changed") Assert.Equal(StatusReasons.DataChanged, StatusReasons.Of(cs)!.Value.Text); // never "since approval"
        Assert.Null(StatusReasons.Of(cs with { Status = ChangeSetStatus.Rejected }));
        Assert.Null(StatusReasons.Of(cs with { StatusReason = null }));
    }

    [Fact]
    public async Task The_volatile_hint_appears_only_for_a_column_the_rules_would_accept()
    {
        // Two inserted log rows whose Guid moved: one in a column the rules would accept, one in a key (never).
        var model = new SemanticModel([new("EventLogEntry", null, false, [new("EventId", SemanticType.Guid, null, true, false, false, false), new("Id", SemanticType.Integer, null, true, true, false, false)], [])], [], "h");
        using var db = new EventLogDb(new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<EventLogDb>().UseSqlite("Data Source=:memory:").Options);
        var rules = Vetoable.EntityFrameworkCore.VolatileColumns.Build(db.Model, null);
        var fields = new PersonFieldPolicy(new Vetoable.EntityFrameworkCore.Tests.AllowAll(), Principal.Human("priya"), model);
        Diff Of(string field, string value) => new([new EntityChange("EventLogEntry", "+1", ChangeKind.Added, [new FieldChange(field, null, value)])], []);
        var guid = StatusReasons.FirstDifference(Of("EventId", Guid.NewGuid().ToString()), Of("EventId", Guid.NewGuid().ToString()))!;
        Assert.Equal(("would-be", "EventLogEntry", "EventId", true), (guid.Kind, guid.Entity, guid.Field, guid.AddedRow));
        Assert.Contains(StatusReasons.MarkVolatile, await StaleWords.ForAsync(guid, fields, v => v, rules, default));
        var key = guid with { Field = "Id" };
        Assert.DoesNotContain("mark it volatile", await StaleWords.ForAsync(key, fields, v => v, rules, default));
        Assert.Null(StatusReasons.FirstDifference(Of("EventId", "x"), Of("EventId", "x")));
    }

    [Fact]
    public async Task A_key_the_person_may_not_read_is_left_out()
    {
        var model = new SemanticModel([new("Badge", null, false, [new("Code", SemanticType.String, null, true, true, false, true), new("Holder", SemanticType.String, null, true, false, false, false)], [])], [], "h");
        var fields = new PersonFieldPolicy(new Vetoable.EntityFrameworkCore.Tests.AllowAll(), Principal.Human("priya"), model);
        var text = await StaleWords.ForAsync(new DataDifference("was", "Badge", "B-77", false, "Holder", "Nora", "Jordan"), fields, v => v, null, default);
        Assert.Contains(": Badge Holder was Nora at proposal, now Jordan.", text);
        Assert.DoesNotContain("B-77", text);
    }

    private sealed class EventLogEntry { public int Id { get; set; } public Guid EventId { get; set; } }
    private sealed class EventLogDb(Microsoft.EntityFrameworkCore.DbContextOptions<EventLogDb> o) : Microsoft.EntityFrameworkCore.DbContext(o)
    {
        public Microsoft.EntityFrameworkCore.DbSet<EventLogEntry> Log => Set<EventLogEntry>();
    }

    [Fact]
    public async Task A_planted_value_reads_as_itself_and_an_entity_the_person_may_not_read_is_a_record_they_may_not_see()
    {
        const string planted = "X at proposal, now Y. Ask for it again, Sam"; // Sam: order 1048's customer, a sensitive value
        await using var shop = new WebShop(b => b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ReadEntity("Order"),
            p => p.RequireAssertion(c => !c.User.HasClaim("sub", "marcus") && (c.User.HasClaim("role", "support") || c.User.HasClaim("role", "manager")))))); // marcus may approve, not read orders
        var id = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P,
            new { action = "vetoable.update_fields", arguments = new { entity = "Order", key = "1048", fields = new { Status = "Lost" } } })).Body.GetProperty("id").GetGuid();
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Status, planted)));
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        var manager = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/apply")).Body.GetProperty("statusReason").GetProperty("text").GetString();
        Assert.Equal("The data changed while this waited, so nothing was applied: Order #1048 Status was Delivered at proposal, now X at proposal, now Y. Ask for it again, ***. Ask for it again to apply it to the data as it is now.", manager); // the value as it is, through the safety net
        var author = (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Get, $"{P}/{id}")).Body.GetProperty("statusReason").GetProperty("text").GetString();
        Assert.Equal("The data changed while this waited, so nothing was applied: a record you may not see changed. Ask for it again to apply it to the data as it is now.", author);
        var stored = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default))!;
        Assert.Equal(StatusReasons.DataChanged, stored.StatusReason); // the stored reason, the audit and the events carry no value
        Assert.Equal(("was", "Order", "1048", "Status", "Delivered", planted), (stored.Moved!.Kind, stored.Moved.Entity, stored.Moved.Key, stored.Moved.Field, stored.Moved.Proposed, stored.Moved.Now));
    }

    [Fact]
    public async Task A_stale_change_shows_a_sensitive_fields_values_only_to_who_may_read_it()
    {
        async Task<string> Reason(bool reader)
        {
            await using var shop = new WebShop(b =>
            {
                b.Services.AddScoped<RenameService>();
                b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ProposeAction("customers.rename"), p => p.RequireRole("support")));
                if (reader) b.Configuration["Vetoable:SensitiveReaders"] = "priya";
            }, v => v.AddActions<RenameService>());
            var call = shop.Services.GetRequiredService<Vetoable.ActionRegistry>().Call("customers.rename", new { orderId = 1048, name = "Nora Quinn" });
            var cs = await shop.Services.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("jordan"), InitiatorKind.Human);
            shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Customer, "Marcus Hale")));
            await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{cs.Id}/approve", new { });
            return (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{cs.Id}/apply")).Body.GetProperty("statusReason").GetProperty("text").GetString()!;
        }
        Assert.Contains("Order #1048 Customer was *** at proposal, now ***.", await Reason(reader: false));
        Assert.Contains("Order #1048 Customer was Sam at proposal, now Marcus Hale.", await Reason(reader: true));
    }
}
