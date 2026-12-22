using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests.Shapes;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0028 §1, §3, §8: what may be declared, how a local time is read, and what a changed declaration does to pending suggestions.</summary>
public class StampedSafetyTests
{
    private static Shop With(string fields, Action<VetoableBuilder>? more = null) =>
        new(configureVetoable: v => { v.Json = VetoableJson.Parse($$"""{ "entities": { {{fields}} } }"""); more?.Invoke(v); });

    private static string StartMessage(Shop shop)
    {
        try { return Assert.Throws<InvalidOperationException>(() => shop.Services.GetRequiredService<StampedColumns>()).Message; }
        finally { shop.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [Fact]
    public void A_token_is_only_what_EF_knows_as_a_concurrency_token()
    {
        // A counter, a status stored as a number and an id are not tokens: declaring them would let any value of them be written unseen.
        Assert.Contains("Shipment.OrderId is stamped token but it is not a concurrency token", StartMessage(With("\"Shipment\": { \"fields\": { \"OrderId\": { \"stamped\": \"token\" } } }")));
        Assert.Contains("Attachment.Tags is stamped token but", StartMessage(With("\"Attachment\": { \"fields\": { \"Tags\": { \"stamped\": \"token\" } } }")));
        using var db = new AbpShapedDb(new DbContextOptionsBuilder<AbpShapedDb>().UseSqlite("DataSource=:memory:").Options);
        var json = (string fields) => VetoableJson.Parse($$"""{ "entities": { "AbpProduct": { "fields": { {{fields}} } } } }""");
        var wrong = Assert.Throws<InvalidOperationException>(() => StampedColumns.Build(db.Model, json("\"CreatorId\": { \"stamped\": \"token\" }"))); // a Guid that is no token
        Assert.Contains("AbpProduct.CreatorId is stamped token but it is not a concurrency token", wrong.Message);
        // Identity's and ABP's ConcurrencyStamp is a string concurrency token: it works.
        Assert.Equal(StampKind.Token, StampedColumns.Build(db.Model, json("\"ConcurrencyStamp\": { \"stamped\": \"token\" }")).Of("AbpProduct")!["ConcurrencyStamp"]);
    }

    [Fact]
    public async Task A_stamped_field_a_row_scope_reads_stops_startup()
    {
        await using var shop = With("\"Ledger\": { \"fields\": { \"LastModifiedBy\": { \"stamped\": \"person\" } } }", v => v.AddRowScope<Ledger>(p => l => l.LastModifiedBy == p.Id));
        var ex = Assert.Throws<InvalidOperationException>(() => shop.Services.GetRequiredService<StampedColumns>());
        Assert.Contains("a row scope reads Ledger.LastModifiedBy", ex.Message);
    }

    [Fact]
    public async Task A_declaration_is_in_the_model_hash_and_leaves_every_signature_alone()
    {
        await using var plain = new Shop();
        await using var declared = With("\"Refund\": { \"fields\": { \"Reason\": { \"stamped\": \"person\" } } }");
        Assert.NotEqual(plain.Services.GetRequiredService<SemanticModel>().Hash, declared.Services.GetRequiredService<SemanticModel>().Hash);
        Assert.Equal(plain.Actions.Call("orders.hold", new { orderId = 1, note = "x" }).SignatureHash, declared.Actions.Call("orders.hold", new { orderId = 1, note = "x" }).SignatureHash);
        Assert.Equal(StampKind.Person, declared.Services.GetRequiredService<SemanticModel>().Entity("Refund")!.Fields.Single(f => f.Name == "Reason").Stamped);
    }

    [Fact]
    public async Task A_suggestion_is_out_of_date_when_the_declaration_of_an_entity_it_touches_changed_and_not_otherwise()
    {
        // ADR 0028 §8: the declarations of the entities in the diff are in the fingerprint. Two apps over one database: the second declares Parcel.Label.
        var path = Path.Combine(Path.GetTempPath(), $"decl{Guid.NewGuid():N}.db");
        Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> use = o => o.UseSqlite($"Data Source={path};Pooling=False");
        await using var before = new Shop(autoApply: false, useDatabase: use);
        before.Query(db => { db.Add(new Parcel { Id = 7, Label = "books", Sender = new ParcelContact { Name = "Sam" } }); return db.SaveChanges(); });
        var parcel = await before.Vetoable.ProposeAsync(before.Actions.Call("parcels.move", new { id = 7, street = "2 New Street", zip = "10001" }), Principal.Human("jordan"), InitiatorKind.Human);
        var courier = await before.Vetoable.ProposeAsync(before.Actions.Call("couriers.hire", new { name = "Nora", street = "1 Road" }), Principal.Human("jordan"), InitiatorKind.Human);
        Assert.Empty(parcel.Diff.Declared); // nothing declared on either entity: fingerprints as before declarations existed
        Assert.StartsWith("v2:", parcel.Fingerprint);

        await using var after = new Shop(autoApply: true, useDatabase: use, seed: false,
            configureVetoable: v => v.Json = VetoableJson.Parse("""{ "entities": { "Parcel": { "fields": { "Label": { "stamped": "person" } } } } }"""));
        var touched = await after.Vetoable.ApproveAsync(parcel.Id, Principal.Human("priya"));
        Assert.Equal(ChangeSetStatus.Stale, touched.Status);
        Assert.Equal(("declaration", "Parcel"), (touched.Moved!.Kind, touched.Moved.Entity));
        var untouched = await after.Vetoable.ApproveAsync(courier.Id, Principal.Human("priya")); // its entity declares nothing in either app
        Assert.True(untouched.Status == ChangeSetStatus.Applied, $"{untouched.Status}: {untouched.StatusReason}");
    }

    private static StampedColumns.Context At(DateTimeOffset now, TimeZoneInfo zone) => new(now, [], new HashSet<string>(), zone);

    [Fact]
    public async Task A_local_clock_without_an_offset_is_read_in_the_apps_zone_and_still_fails_closed()
    {
        await using var shop = new Shop();
        var stamped = shop.Services.GetRequiredService<StampedColumns>();
        var utcMinus5 = TimeZoneInfo.CreateCustomTimeZone("test-5", TimeSpan.FromHours(-5), "test-5", "test-5");
        var utcPlus9 = TimeZoneInfo.CreateCustomTimeZone("test+9", TimeSpan.FromHours(9), "test+9", "test+9");
        var now = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        string? Check(string after, TimeZoneInfo zone) => stamped.Verify("Ledger", "1", "CreatedAt", StampKind.Time, null, after, At(now, zone));
        Assert.Null(Check("2026-12-19T05:00:30.0000000", utcMinus5));   // DateTime.Now in UTC-5, read back from a column without an offset
        Assert.Null(Check("2026-12-19T19:01:00.0000000", utcPlus9));    // the same in UTC+9
        Assert.Null(Check("2026-12-19T10:00:30.0000000", utcMinus5));   // UTC written without an offset
        Assert.Null(Check("2026-12-19T05:00:30.0000000-05:00", utcPlus9)); // with an offset the zone does not matter
        Assert.NotNull(Check("2026-12-19T05:00:30.0000000", utcPlus9));  // far from the clock in every reading
        Assert.NotNull(Check("2026-12-21T05:00:30.0000000", utcMinus5)); // two days away
        Assert.NotNull(Check("not a time", utcMinus5));
    }

    [Fact]
    public async Task Bytes_are_a_token_only_in_the_form_Vetoable_writes_them()
    {
        await using var shop = new Shop();
        var stamped = shop.Services.GetRequiredService<StampedColumns>();
        var run = At(DateTimeOffset.UtcNow, TimeZoneInfo.Utc);
        string? Check(string after) => stamped.Verify("Ledger", "1", "Version", StampKind.Token, null, after, run);
        Assert.Null(Check($"sha256:{new string('a', 64)} (8 bytes)"));
        Assert.NotNull(Check("sha256:drop table users"));
        Assert.NotNull(Check($"sha256:{new string('g', 64)} (8 bytes)"));
    }

    [Fact]
    public void A_complex_type_in_a_JSON_column_or_with_a_nested_one_is_not_a_field_of_its_owner()
    {
        using var db = new ShapesDb(new DbContextOptionsBuilder<ShapesDb>().UseSqlite("DataSource=:memory:")
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, PerShape>().Options, bad: true);
        var paths = NestedFields.Of(db.Model.FindEntityType(typeof(Home))!).Select(f => f.Path).ToList();
        Assert.DoesNotContain(paths, p => p.StartsWith("JsonComplex.", StringComparison.Ordinal)); // JSON column
        Assert.DoesNotContain(paths, p => p.StartsWith("Street.", StringComparison.Ordinal));      // has a nested complex type
        Assert.Contains("Plain.Number", paths);                                                    // single-level: shown
    }

    private sealed class PerShape : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => new object();
    }
}
