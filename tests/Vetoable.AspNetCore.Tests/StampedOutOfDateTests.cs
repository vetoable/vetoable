using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0028 §3 on the card (ADR 0016 §5): "out of date" says what the apply will find. A stamped field that is set reads
/// "(set when applied)" in the suggestion, so its value now is no difference and is never shown as "now"; every other field, and a
/// stamp that goes from empty to set or back, is compared as the apply compares it. An app with the stock audit interceptor of the
/// Clean Architecture template: a time, a person and a version token written on every save.
/// </summary>
public class StampedOutOfDateTests
{
    private const string P = "/vetoable/changesets";
    private const string Shown = "(set when applied)";
    private static readonly string[] Actions = ["ledgers.open", "ledgers.rename", "ledgers.rename_and_restore_other", "ledgers.touch"];

    /// <param name="interceptor">False: an app that stamps in its own code (the tape's time, ActingAs), so a seeded row has no stamp yet.</param>
    private static (WebShop Shop, AuditStamps Audit) Make(bool interceptor = true)
    {
        var audit = new AuditStamps { User = "seed" };
        var shop = new WebShop(
            configure: b =>
            {
                b.Services.AddScoped<LedgerService>();
                if (interceptor) b.Services.ConfigureDbContext<ShopDb>(o => o.AddInterceptors(audit));
                b.Services.AddAuthorization(o => { foreach (var a in Actions) o.AddPolicy(VetoablePolicies.ProposeAction(a), p => p.RequireRole("support")); });
            },
            vetoable: v => v.AddActions<LedgerService>());
        // A row saved before: every stamped field already holds a value.
        shop.Query(db => { db.Add(new Ledger { Id = 1, Title = "old" }); return db.SaveChanges(); });
        audit.User = "jordan";
        return (shop, audit);
    }

    private static async Task<JsonElement> Propose(WebShop shop, string action, object arguments)
    {
        var (status, body, _) = await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, P, new { action, arguments });
        Assert.True(status == 201, body.GetRawText());
        return body;
    }

    private static async Task<JsonElement> Get(WebShop shop, string who, string path) => (await shop.Http(shop.Token(who)).Send(HttpMethod.Get, path)).Body;

    private static async Task<JsonElement> Decide(WebShop shop, AuditStamps audit, Guid id)
    {
        audit.User = "priya"; // the apply runs as the person who clicks
        var approved = await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        Assert.True(approved.Status == 200, approved.Body.GetRawText());
        await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/apply");
        return await Get(shop, "priya", $"{P}/{id}");
    }

    private static IEnumerable<JsonElement> Fields(JsonElement cs) => cs.GetProperty("changes").EnumerateArray().SelectMany(c => c.GetProperty("fields").EnumerateArray());

    private static JsonElement Field(JsonElement cs, string field) => Fields(cs).First(f => f.GetProperty("field").GetString() == field);

    private static void NotOutOfDate(JsonElement cs)
    {
        Assert.Equal("Pending", cs.GetProperty("status").GetString());
        Assert.False(cs.GetProperty("outOfDate").GetBoolean(), cs.GetRawText());
        Assert.All(Fields(cs), f => Assert.Equal(JsonValueKind.Null, f.GetProperty("now").ValueKind)); // no "now" chip, on a stamp least of all
    }

    [Fact]
    public async Task A_fresh_update_of_a_row_whose_stamps_hold_values_is_not_out_of_date()
    {
        var (shop, _) = Make();
        await using var _1 = shop;
        var proposed = await Propose(shop, "ledgers.rename", new { id = 1, title = "new" });
        foreach (var stamp in new[] { "LastModified", "LastModifiedBy", "Version" }) // the case: the row's value is never "(set when applied)"
            Assert.Equal((Shown, Shown), (Field(proposed, stamp).GetProperty("before").GetString(), Field(proposed, stamp).GetProperty("after").GetString()));
        NotOutOfDate(proposed); // the proposal's own answer
        var id = proposed.GetProperty("id").GetGuid();
        var card = await Get(shop, "priya", $"{P}/{id}"); // what the console reads for the card
        NotOutOfDate(card);
        Assert.True(card.GetProperty("canApprove").GetBoolean());
        var listed = (await Get(shop, "priya", $"{P}?view=all")).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("outOfDate").ValueKind); // a list does not read the rows: it never says
    }

    [Fact]
    public async Task A_field_that_is_not_stamped_and_moved_still_makes_it_out_of_date_and_only_that_field_shows_now()
    {
        var (shop, audit) = Make();
        await using var _1 = shop;
        var id = (await Propose(shop, "ledgers.rename", new { id = 1, title = "new" })).GetProperty("id").GetGuid();
        audit.User = "marcus"; // someone else saves the row: the title, and with it every stamp
        shop.Query(db => { db.Ledgers.Single().Title = "theirs"; return db.SaveChanges(); });
        var card = await Get(shop, "priya", $"{P}/{id}");
        Assert.True(card.GetProperty("outOfDate").GetBoolean());
        Assert.Equal(["Title"], Fields(card).Where(f => f.GetProperty("now").ValueKind != JsonValueKind.Null).Select(f => f.GetProperty("field").GetString()));
        Assert.Equal("theirs", Field(card, "Title").GetProperty("now").GetString());
        Assert.Equal("Stale", (await Decide(shop, audit, id)).GetProperty("status").GetString()); // and the apply agrees
    }

    [Fact]
    public async Task A_row_someone_else_saved_so_that_only_its_stamps_moved_is_not_out_of_date_and_applies()
    {
        var (shop, audit) = Make();
        await using var _1 = shop;
        var id = (await Propose(shop, "ledgers.rename", new { id = 1, title = "new" })).GetProperty("id").GetGuid();
        var before = shop.Query(db => db.Ledgers.Single().Version);
        audit.User = "marcus";
        shop.Query(db => { db.Entry(db.Ledgers.Single()).State = EntityState.Modified; return db.SaveChanges(); }); // a save that changes nothing but the stamps
        Assert.Equal(("old", "marcus"), shop.Query(db => (db.Ledgers.Single().Title, db.Ledgers.Single().LastModifiedBy)));
        Assert.NotEqual(before, shop.Query(db => db.Ledgers.Single().Version));
        NotOutOfDate(await Get(shop, "priya", $"{P}/{id}")); // the apply does not compare them (ADR 0028 §3), so the card does not either
        var done = await Decide(shop, audit, id);
        Assert.True(done.GetProperty("status").GetString() == "Applied", done.GetRawText());
        Assert.Equal(("new", "priya"), shop.Query(db => (db.Ledgers.Single().Title, db.Ledgers.Single().LastModifiedBy)));
    }

    [Fact]
    public async Task A_stamp_that_was_empty_and_is_set_now_is_out_of_date_as_the_apply_will_find()
    {
        var (shop, audit) = Make();
        await using var _1 = shop;
        shop.Query(db => db.Database.ExecuteSqlRaw("UPDATE Ledgers SET LastModified = NULL, LastModifiedBy = NULL")); // a row never saved by a person
        var proposed = await Propose(shop, "ledgers.rename", new { id = 1, title = "new" });
        Assert.Equal(JsonValueKind.Null, Field(proposed, "LastModifiedBy").GetProperty("before").ValueKind); // empty -> (set when applied)
        NotOutOfDate(proposed);
        var id = proposed.GetProperty("id").GetGuid();
        audit.User = "marcus";
        shop.Query(db => { db.Entry(db.Ledgers.Single()).State = EntityState.Modified; return db.SaveChanges(); });
        Assert.True((await Get(shop, "priya", $"{P}/{id}")).GetProperty("outOfDate").GetBoolean()); // "empty" is a value, and it is not empty now
        Assert.Equal("Stale", (await Decide(shop, audit, id)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_stamp_to_be_cleared_that_is_empty_now_is_out_of_date_as_the_apply_will_find()
    {
        var (shop, audit) = Make();
        await using var _1 = shop;
        shop.Query(db => { db.Add(new Ledger { Id = 2, Title = "other", DeletedAt = DateTimeOffset.UtcNow }); return db.SaveChanges(); });
        var proposed = await Propose(shop, "ledgers.rename_and_restore_other", new { id = 1, title = "new", otherId = 2 });
        NotOutOfDate(proposed);
        var id = proposed.GetProperty("id").GetGuid();
        shop.Query(db => db.Database.ExecuteSqlRaw("UPDATE Ledgers SET DeletedAt = NULL WHERE Id = 2")); // restored by someone else meanwhile
        Assert.True((await Get(shop, "priya", $"{P}/{id}")).GetProperty("outOfDate").GetBoolean());
        Assert.Equal("Stale", (await Decide(shop, audit, id)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_take_back_of_a_row_with_stamps_is_not_out_of_date_and_applies()
    {
        var (shop, audit) = Make();
        await using var _1 = shop;
        // The take-back of an insert deletes the row; the take-back of an update sets it back. Both name stamped fields that hold values.
        foreach (var (action, arguments) in new (string, object)[] { ("ledgers.open", new { id = 7, title = "opened" }), ("ledgers.rename", new { id = 1, title = "new" }) })
        {
            audit.User = "jordan";
            var id = (await Propose(shop, action, arguments)).GetProperty("id").GetGuid();
            Assert.Equal("Applied", (await Decide(shop, audit, id)).GetProperty("status").GetString());
            var asked = await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/revert");
            Assert.True(asked.Status is 200 or 201, asked.Body.GetRawText());
            var back = asked.Body.GetProperty("id").GetGuid();
            Assert.NotEqual(id, back);
            NotOutOfDate(asked.Body);
            var card = await Get(shop, "marcus", $"{P}/{back}");
            NotOutOfDate(card);
            Assert.Contains(Fields(card), f => f.GetProperty("before").GetString() == Shown); // it does name a stamp
            await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{back}/approve", new { });
            await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{back}/apply");
            var done = await Get(shop, "marcus", $"{P}/{back}");
            Assert.True(done.GetProperty("status").GetString() == "Applied", done.GetRawText());
        }
        Assert.Equal(["old"], shop.Query(db => db.Ledgers.Select(l => l.Title).ToList()));
    }

    [Fact]
    public async Task A_text_that_really_is_the_placeholder_in_a_field_that_is_not_stamped_is_a_value_like_any_other()
    {
        var (shop, audit) = Make();
        await using var _1 = shop;
        shop.Query(db => { db.Ledgers.Single().Title = Shown; return db.SaveChanges(); }); // someone named a ledger "(set when applied)"
        audit.User = "jordan";
        var proposed = await Propose(shop, "ledgers.rename", new { id = 1, title = "new" });
        Assert.Equal(Shown, Field(proposed, "Title").GetProperty("before").GetString());
        NotOutOfDate(proposed);
        var id = proposed.GetProperty("id").GetGuid();
        audit.User = "marcus";
        shop.Query(db => { db.Ledgers.Single().Title = "theirs"; return db.SaveChanges(); });
        var card = await Get(shop, "priya", $"{P}/{id}");
        Assert.True(card.GetProperty("outOfDate").GetBoolean()); // the model says Title is an ordinary field: compared
        Assert.Equal("theirs", Field(card, "Title").GetProperty("now").GetString());
        Assert.Equal("Stale", (await Decide(shop, audit, id)).GetProperty("status").GetString());
    }

    private static WebShop OnFile(string file, string? json) => new(
        vetoable: v => { if (json is not null) v.Json = Vetoable.VetoableJson.Parse(json); },
        useDatabase: o => o.UseSqlite($"Data Source={file}"));

    [Fact]
    public async Task A_field_that_was_stamped_when_suggested_and_is_not_declared_any_more_is_compared_as_the_apply_compares_it()
    {
        var file = Path.Combine(Path.GetTempPath(), $"vetoable-stamp-{Guid.NewGuid():N}.db");
        try
        {
            // The app as it was: Parcel.Label declared stamped, so a change of the parcel names it as "(set when applied)" (ADR 0028 §2).
            Guid id;
            await using (var was = OnFile(file, """{ "entities": { "Parcel": { "fields": { "Label": { "stamped": "person" } } } } }"""))
            {
                was.Query(db => { db.Add(new Parcel { Id = 5, Label = "Sam", Dest = new ParcelAddress { Street = "1 Old St", ZipCode = "10000", City = "Lviv" } }); return db.SaveChanges(); });
                var proposed = await Propose(was, "parcels.move", new { id = 5, street = "2 New St", zip = "20000" });
                Assert.Equal((Shown, Shown), (Field(proposed, "Label").GetProperty("before").GetString(), Field(proposed, "Label").GetProperty("after").GetString()));
                NotOutOfDate(proposed);
                id = proposed.GetProperty("id").GetGuid();
                was.Query(db => db.Orders.ExecuteDelete()); // the next start seeds the same order again (the test host's own seed)
                await was.App.StopAsync();
                // The same app and data, with the declaration taken out before anyone approved.
                await using var now = OnFile(file, null);
                var card = await Get(now, "priya", $"{P}/{id}");
                Assert.True(card.GetProperty("outOfDate").GetBoolean(), card.GetRawText()); // Label is an ordinary field now: "Sam" is not what the suggestion shows
                Assert.Equal("Sam", Field(card, "Label").GetProperty("now").GetString());
                await now.Http(now.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
                await now.Http(now.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/apply");
                Assert.Equal("Stale", (await Get(now, "priya", $"{P}/{id}")).GetProperty("status").GetString()); // and the apply agrees
            }
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); }
    }

    [Fact]
    public async Task A_take_back_of_a_change_that_set_a_stamp_from_empty_is_not_out_of_date_and_clears_it_again()
    {
        var (shop, audit) = Make(interceptor: false);
        await using var _1 = shop;
        Assert.Null(shop.Query(db => db.Ledgers.Single().LastModified)); // never stamped
        var id = (await Propose(shop, "ledgers.touch", new { id = 1 })).GetProperty("id").GetGuid();
        Assert.Equal("Applied", (await Decide(shop, audit, id)).GetProperty("status").GetString());
        Assert.NotNull(shop.Query(db => db.Ledgers.Single().LastModified));
        var asked = await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/revert");
        Assert.True(asked.Status is 200 or 201, asked.Body.GetRawText());
        var back = asked.Body.GetProperty("id").GetGuid();
        NotOutOfDate(asked.Body);
        var card = await Get(shop, "marcus", $"{P}/{back}");
        NotOutOfDate(card); // the stamp it clears is still set: nothing moved
        Assert.Equal((Shown, JsonValueKind.Null), (Field(card, "LastModified").GetProperty("before").GetString(), Field(card, "LastModified").GetProperty("after").ValueKind)); // (set when applied) -> empty (ADR 0028 §6)
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{back}/approve", new { });
        await shop.Http(shop.Token("marcus")).Send(HttpMethod.Post, $"{P}/{back}/apply");
        var done = await Get(shop, "marcus", $"{P}/{back}");
        Assert.True(done.GetProperty("status").GetString() == "Applied", done.GetRawText());
        Assert.Equal(("old", null), shop.Query(db => (db.Ledgers.Single().Title, db.Ledgers.Single().LastModified)));
    }

    [Theory]
    [InlineData(Shown, Shown, "2026-12-21T10:00:00.0000000+00:00", false)] // set, and set again by someone else
    [InlineData(Shown, Shown, null, false)] // a person field shown though never written (ADR 0028 §2) may be empty: not a difference the card can judge
    [InlineData(Shown, null, "x", false)] // to be cleared (or a deleted row's stamp), still set
    [InlineData(Shown, null, null, true)] // to be cleared, cleared meanwhile: the apply's run would not change it
    [InlineData(null, Shown, "x", true)] // was empty, set meanwhile
    [InlineData(null, Shown, null, false)]
    public void The_rule_for_a_stamp(string? before, string? after, string? now, bool moved) =>
        Assert.Equal(moved, PersonCard.Moved(new FieldChange("F", before, after), now, stamp: true));

    [Theory]
    [InlineData("a", "b", "a", false)]
    [InlineData("a", "b", "c", true)]
    [InlineData("a", "b", null, true)]
    [InlineData(Shown, "b", "c", true)] // the text of a value, not a stamp
    [InlineData(Shown, Shown, "c", true)]
    [InlineData(Shown, "b", Shown, false)]
    public void The_rule_for_any_other_field(string? before, string? after, string? now, bool moved) =>
        Assert.Equal(moved, PersonCard.Moved(new FieldChange("F", before, after), now, stamp: false));

    [Fact]
    public async Task What_is_a_stamp_is_what_the_model_declares_and_the_text_alone_only_where_the_model_has_no_such_field()
    {
        await using var shop = new WebShop();
        var model = shop.Services.GetRequiredService<SemanticModel>();
        var shown = new FieldChange("LastModified", Shown, Shown);
        Assert.True(PersonCard.IsStamp("Ledger", shown, model));
        Assert.True(PersonCard.IsStamp("Ledger", new FieldChange("DeletedAt", Shown, null), model));
        Assert.True(PersonCard.IsStamp("Ledger", new FieldChange("DeletedAt", null, Shown), model));
        Assert.False(PersonCard.IsStamp("Ledger", new FieldChange("LastModified", "a", "b"), model)); // a real value (an applied diff)
        Assert.False(PersonCard.IsStamp("Ledger", new FieldChange("Title", Shown, "new"), model)); // an ordinary field
        Assert.True(PersonCard.IsStamp("Ledger", new FieldChange("NotInTheModel", Shown, Shown), model)); // a hidden field: the model does not list it
        Assert.True(PersonCard.IsStamp("NoSuchEntity", shown, model));
        Assert.True(PersonCard.IsStamp("Ledger", new FieldChange("Title", Shown, "new"), null)); // no model at all
    }
}
