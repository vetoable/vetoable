using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0021 §1: only values that mean nothing to people may be volatile, and how an inserted row reads.</summary>
public class VolatileColumnsTests
{
    private sealed class Ticket { public int Id { get; set; } public Guid Token { get; set; } public decimal Amount { get; set; } public string Note { get; set; } = ""; }
    private sealed class Order { public int Id { get; set; } }
    private sealed class Owner { public Guid Id { get; set; } }
    private sealed class Pass { public int Id { get; set; } public Guid OwnerId { get; set; } public Owner? Owner { get; set; } }
    private sealed class Refund { public int Id { get; set; } public int OrderId { get; set; } public Order? Order { get; set; } public DateTime EffectiveDate { get; set; } public string RunTransactionId { get; set; } = ""; }
    private sealed class EventLogEntry
    {
        public int Id { get; set; }
        public string Kind { get; set; } = "";
        public Guid EventId { get; set; }
        public DateTime At { get; set; }
        public string RunTransactionId { get; set; } = "";
        public string Payload { get; set; } = "";
        public decimal Amount { get; set; }
    }
    private sealed class Db(DbContextOptions<Db> o) : DbContext(o)
    {
        public DbSet<Ticket> Tickets => Set<Ticket>();
        public DbSet<Order> Orders => Set<Order>();
        public DbSet<Owner> Owners => Set<Owner>();
        public DbSet<Pass> Passes => Set<Pass>();
        public DbSet<Refund> Refunds => Set<Refund>();
        public DbSet<EventLogEntry> Log => Set<EventLogEntry>();
    }

    private static VolatileColumns Build(string json)
    {
        using var db = new Db(new DbContextOptionsBuilder<Db>().UseSqlite("Data Source=:memory:").Options);
        return VolatileColumns.Build(db.Model, VetoableJson.Parse(json));
    }

    [Fact]
    public void In_a_log_table_guids_dates_and_a_transaction_id_may_be_volatile_and_a_guid_is_replaced_wherever_it_is_in_its_row()
    {
        var v = Build("""{ "entities": { "EventLogEntry": { "fields": { "EventId": { "volatile": true }, "At": { "volatile": true }, "RunTransactionId": { "volatile": true }, "Payload": { "volatileJson": ["$.Meta.At"] } } } } }""");
        var g = Guid.NewGuid().ToString();
        var shown = v.Mask("EventLogEntry", new Dictionary<string, string?>
        {
            ["EventId"] = g, ["At"] = "2026-12-14T10:00:00", ["RunTransactionId"] = "tx", ["Amount"] = "5", ["Kind"] = $"see {g}",
            ["Payload"] = $$"""{"Id":"{{g}}","Meta":{"At":"2026-12-14T10:00:00"},"Amount":5}""",
        });
        Assert.Equal((VolatileColumns.Placeholder, VolatileColumns.Placeholder, VolatileColumns.Placeholder, "5"), (shown["EventId"], shown["At"], shown["RunTransactionId"], shown["Amount"]));
        Assert.Equal("""{"Id":"(set when applied)","Meta":{"At":"(set when applied)"},"Amount":5}""", shown["Payload"]);
        Assert.Equal("see (set when applied)", shown["Kind"]);
        Assert.Equal(VolatileColumns.Placeholder, Build("""{ "entities": { "Ticket": { "fields": { "Token": { "volatile": true } } } } }""")
            .Mask("Ticket", new Dictionary<string, string?> { ["Token"] = g })["Token"]); // a business table: a Guid only
    }

    [Theory]
    [InlineData("""{ "entities": { "Refund": { "fields": { "OrderId": { "volatile": true } } } } }""", "Refund.OrderId is volatile but is a foreign key")]
    [InlineData("""{ "entities": { "Refund": { "fields": { "Id": { "volatile": true } } } } }""", "Refund.Id is volatile but is a key")]
    [InlineData("""{ "entities": { "Refund": { "fields": { "EffectiveDate": { "volatile": true } } } } }""", "Refund is not an event-log or outbox table: there only a Guid may be volatile")]
    [InlineData("""{ "entities": { "Refund": { "fields": { "RunTransactionId": { "volatile": true } } } } }""", "Refund is not an event-log or outbox table")]
    [InlineData("""{ "entities": { "EventLogEntry": { "fields": { "Amount": { "volatile": true } } } } }""", "EventLogEntry.Amount is volatile but is Decimal")]
    [InlineData("""{ "entities": { "Ticket": { "fields": { "Amount": { "volatileJson": ["$.A"] } } } } }""", "Ticket.Amount has volatileJson but is not a string field")]
    [InlineData("""{ "entities": { "Ticket": { "eventType": "Note" } } }""", "Ticket is not an event-log or outbox table")]
    [InlineData("""{ "entities": { "EventLogEntry": { "eventType": "Nope" } } }""", "Nope is not a string field of EventLogEntry")]
    public void Anything_that_means_something_to_people_stops_startup(string json, string why) =>
        Assert.Contains(why, Assert.Throws<InvalidOperationException>(() => Build(json)).Message);

    [Fact]
    public void A_log_table_may_name_its_event_type_and_the_rules_say_what_they_would_accept()
    {
        var v = Build("""{ "entities": { "EventLogEntry": { "eventType": "Kind" } } }""");
        Assert.Equal("Kind", v.Of("EventLogEntry")!.EventTypeField);
        Assert.True(v.IsLogTable("EventLogEntry"));
        Assert.False(v.IsLogTable("Ticket"));
        Assert.True(v.WouldAccept("EventLogEntry", "At"));
        Assert.True(v.WouldAccept("Ticket", "Token"));
        Assert.False(v.WouldAccept("Refund", "EffectiveDate"));
        Assert.False(v.WouldAccept("Refund", "OrderId"));
        Assert.False(v.WouldAccept("Owner", "Id"));      // a Guid key means something to people
        Assert.False(v.WouldAccept("Pass", "OwnerId"));  // so does a Guid foreign key
    }
}
