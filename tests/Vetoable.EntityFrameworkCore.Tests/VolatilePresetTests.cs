using Microsoft.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests.Presets;

namespace MassTransit.Lookalike
{
    /// <summary>MassTransit's outbox row, as far as the preset reads it: by its name and namespace.</summary>
    public sealed class OutboxMessage
    {
        public long SequenceNumber { get; set; }
        public Guid MessageId { get; set; }
        public DateTime SentTime { get; set; }
        public DateTime? EnqueueTime { get; set; }
        public string MessageType { get; set; } = "";
        public string Body { get; set; } = "";
    }
}

namespace Vetoable.EntityFrameworkCore.Tests.Presets
{
    /// <summary>eShop's event log row, without TransactionId (a preset field the app does not have is left out).</summary>
    public sealed class IntegrationEventLogEntry
    {
        public int Id { get; set; }
        public Guid EventId { get; set; }
        public DateTime CreationTime { get; set; }
        public string Content { get; set; } = "";
        public string EventTypeName { get; set; } = "";
    }

    /// <summary>Not MassTransit's: no preset.</summary>
    public sealed class OutboxMessage
    {
        public int Id { get; set; }
        public Guid MessageId { get; set; }
    }

    public sealed class Ticket
    {
        public int Id { get; set; }
        public Guid Token { get; set; }
        public DateTime Due { get; set; }
        public int OwnerId { get; set; }
    }

    public sealed class PresetDb(DbContextOptions<PresetDb> o) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<IntegrationEventLogEntry>();
            b.Entity<MassTransit.Lookalike.OutboxMessage>().HasKey(m => m.SequenceNumber);
            b.Entity<OutboxMessage>().ToTable("PlainOutbox");
            b.Entity<Ticket>();
            b.AddVetoable();
        }
    }
}

namespace Vetoable.EntityFrameworkCore.Tests
{
    /// <summary>
    /// ADR 0021: eShop's event log and MassTransit's outbox are known without a word in vetoable.json; a value new on every run
    /// reads "(set when applied)" in the field, in the JSON paths named, and wherever its Guid appears in the row.
    /// </summary>
    public class VolatilePresetTests
    {
        private static Microsoft.EntityFrameworkCore.Metadata.IModel Model() =>
            new PresetDb(new DbContextOptionsBuilder<PresetDb>().UseSqlite("DataSource=:memory:").Options).Model;

        private static VolatileColumns Build(string? json = null) => VolatileColumns.Build(Model(), json is null ? null : VetoableJson.Parse(json));

        [Fact]
        public void The_eshop_event_log_and_the_masstransit_outbox_are_known_by_name()
        {
            var v = Build();
            var log = v.Of("IntegrationEventLogEntry")!;
            Assert.Equal(["CreationTime", "EventId"], log.Fields.Order());
            Assert.Equal(["$.Id", "$.CreationDate"], log.JsonPaths["Content"]);
            Assert.Equal("EventTypeName", log.EventTypeField);
            var outbox = v.Of("OutboxMessage");
            Assert.NotNull(outbox);
            Assert.Equal(["EnqueueTime", "MessageId", "SentTime"], outbox!.Fields.Order());
            Assert.Equal(("MessageType", 0), (outbox.EventTypeField, outbox.JsonPaths.Count));
            Assert.Null(v.Of("Ticket"));
            Assert.Null(v.Of("ChangeSetRow"));
        }

        [Fact]
        public void An_ordinary_table_may_declare_only_a_guid_volatile()
        {
            var v = Build("""{ "entities": { "Ticket": { "fields": { "Token": { "volatile": true } } } } }""");
            Assert.Equal(["Token"], v.Of("Ticket")!.Fields);
            Assert.True(v.WouldAccept("Ticket", "Token"));
            Assert.False(v.WouldAccept("Ticket", "Due"));
            Assert.False(v.WouldAccept("Ticket", "Id"));
            Assert.Throws<InvalidOperationException>(() => Build("""{ "entities": { "Ticket": { "fields": { "Due": { "volatile": true } } } } }"""));
            Assert.Throws<InvalidOperationException>(() => Build("""{ "entities": { "Ticket": { "fields": { "Nope": { "volatile": true } } } } }"""));
            Assert.Throws<InvalidOperationException>(() => Build("""{ "entities": { "Ticket": { "fields": { "Id": { "volatile": true } } } } }"""));
            Assert.Throws<InvalidOperationException>(() => Build("""{ "entities": { "Ticket": { "fields": { "Token": { "volatileJson": ["$.a"] } } } } }"""));
            Assert.Throws<InvalidOperationException>(() => Build("""{ "entities": { "Ticket": { "eventType": "Token" } } }"""));
            Assert.Null(Build("""{ "entities": { "Ticket": { "fields": { "Token": { "volatile": false } } } } }""").Of("Ticket"));
        }

        [Fact]
        public void A_new_row_shows_its_volatile_values_and_their_guids_as_set_when_applied()
        {
            var v = Build();
            var id = Guid.NewGuid().ToString();
            var shown = v.Mask("IntegrationEventLogEntry", new Dictionary<string, string?>
            {
                ["EventId"] = id, ["CreationTime"] = "2027-03-01T12:00:00", ["Content"] = $$"""{"Id":"{{id.ToUpperInvariant()}}","CreationDate":"x","Price":5}""",
                ["EventTypeName"] = $"PriceChanged {id}", ["Id"] = null,
            });
            Assert.Equal(VolatileColumns.Placeholder, shown["EventId"]);
            Assert.Equal(VolatileColumns.Placeholder, shown["CreationTime"]);
            Assert.Equal("""{"Id":"(set when applied)","CreationDate":"(set when applied)","Price":5}""", shown["Content"]);
            Assert.Equal("PriceChanged (set when applied)", shown["EventTypeName"]);
            Assert.Null(shown["Id"]);

            var plain = new Dictionary<string, string?> { ["Token"] = id };
            Assert.Same(plain, v.Mask("Ticket", plain));
        }

        [Fact]
        public void Only_simple_paths_of_a_json_object_are_masked_and_other_text_stays()
        {
            Assert.Equal("""{"a":{"b":"(set when applied)","c":1},"d":2}""", VolatileColumns.MaskJson("""{"a":{"b":"x","c":1},"d":2}""", ["$.a.b", "$.a.z", "$.q.r"]));
            Assert.Equal("not json", VolatileColumns.MaskJson("not json", ["$.a"]));
            Assert.Equal("[1,2]", VolatileColumns.MaskJson("[1,2]", ["$.a"]));
            Assert.Equal("""{"a":5}""", VolatileColumns.MaskJson("""{"a":5}""", ["$.a.b"]));
        }
    }
}
