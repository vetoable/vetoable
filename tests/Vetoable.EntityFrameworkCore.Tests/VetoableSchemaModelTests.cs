using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// The tables AddVetoable maps into the app's own context (R4, ADR 0011, ADR 0016 §1, ADR 0023). They are a stored contract:
/// a host's migrations and every existing database depend on these names, keys, lengths and indexes (schema version 4).
/// </summary>
public class VetoableSchemaModelTests
{
    private sealed class Db(DbContextOptions<Db> o, bool exclude) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            VetoableModelBuilderExtensions.AddVetoable(b, exclude);
            VetoableModelBuilderExtensions.AddVetoable(b, exclude); // said twice: once is enough
        }
    }

    /// <summary>A model built afresh for every context: EF otherwise builds it once per process and the mapping is not run again.</summary>
    private sealed class Cache : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => new object();
    }

    private static IModel Model(bool exclude = false)
    {
        var options = new DbContextOptionsBuilder<Db>().UseSqlite("DataSource=:memory:")
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, Cache>().Options;
        using var db = new Db(options, exclude);
        return db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;
    }

    private static IEntityType T<TRow>(IModel m) => m.FindEntityType(typeof(TRow))!;
    private static int? Max<TRow>(IModel m, string p) => T<TRow>(m).FindProperty(p)!.GetMaxLength();

    private static string[][] Indexes<TRow>(IModel m, bool unique = false) =>
        T<TRow>(m).GetIndexes().Where(i => i.IsUnique == unique).Select(i => i.Properties.Select(p => p.Name).ToArray()).OrderBy(n => string.Join(",", n)).ToArray();

    [Fact]
    public void Each_table_has_its_name_in_the_vetoable_schema_and_its_key()
    {
        var m = Model();
        Assert.Equal([("Audit", "Seq"), ("AuditHeads", "ChainId"), ("ChangeSetInstructions", "ChangeSetId,Source,InstructionId,Version"), ("ChangeSetRecords", "Id"), ("ChangeSets", "Id"), ("Outbox", "Id"), ("Packages", "Id"), ("Questions", "Id"), ("Schema", "Id")],
            m.GetEntityTypes().Select(t => (t.GetTableName()!, string.Join(",", t.FindPrimaryKey()!.Properties.Select(p => p.Name)))).Order());
        Assert.All(m.GetEntityTypes(), t => Assert.Equal("vetoable", t.GetSchema()));
        Assert.All(m.GetEntityTypes(), t => Assert.False(t.IsTableExcludedFromMigrations()));
        Assert.All(Model(exclude: true).GetEntityTypes(), t => Assert.True(t.IsTableExcludedFromMigrations()));
    }

    [Fact]
    public void A_change_is_written_by_version_and_listed_by_status_time_and_author()
    {
        var m = Model();
        Assert.True(T<ChangeSetRow>(m).FindProperty(nameof(ChangeSetRow.Version))!.IsConcurrencyToken);
        Assert.False(T<ChangeSetRow>(m).FindProperty(nameof(ChangeSetRow.Status))!.IsConcurrencyToken);
        Assert.Equal((32, 256, 16), (Max<ChangeSetRow>(m, "Status"), Max<ChangeSetRow>(m, "AuthorId"), Max<ChangeSetRow>(m, "AuthorKind")));
        Assert.Equal((256, 256), (Max<ChangeSetRow>(m, "AgentId"), Max<ChangeSetRow>(m, "ActionName"))); // ADR 0024
        Assert.Equal([["ActionName", "CreatedAtTicks"], ["AgentId", "CreatedAtTicks"], ["AuthorId", "CreatedAtTicks"], ["Status"], ["Status", "CreatedAtTicks"], ["Status", "ExpiresAtTicks"]], Indexes<ChangeSetRow>(m));
        Assert.Empty(Indexes<ChangeSetRow>(m, unique: true));
    }

    [Fact]
    public void Records_audit_outbox_and_questions_keep_their_lengths_and_indexes()
    {
        var m = Model();
        Assert.Equal((128, 512), (Max<ChangeSetRecordRow>(m, "Entity"), Max<ChangeSetRecordRow>(m, "Key")));
        Assert.Equal([["Entity", "Key"]], Indexes<ChangeSetRecordRow>(m));
        Assert.Equal([["ChangeSetId", "Entity", "Key"]], Indexes<ChangeSetRecordRow>(m, unique: true));
        Assert.Equal(ValueGenerated.OnAdd, T<ChangeSetRecordRow>(m).FindProperty("Id")!.ValueGenerated);

        Assert.Equal(512, Max<AuditRow>(m, "ActorId"));
        Assert.Equal([["ActorId"], ["AtTicks"], ["ChangeSetId", "Seq"]], Indexes<AuditRow>(m));
        Assert.Equal(ValueGenerated.OnAdd, T<AuditRow>(m).FindProperty("Seq")!.ValueGenerated);

        Assert.Equal([["DispatchedAtUtc"]], Indexes<OutboxRow>(m));

        Assert.Equal((256, 32, QuestionRow.MaxText, 256), (Max<QuestionRow>(m, "AskedBy"), Max<QuestionRow>(m, "StatusAtAsk"), Max<QuestionRow>(m, "Text"), Max<QuestionRow>(m, "Model")));
        Assert.Equal([["ChangeSetId", "Seq"]], Indexes<QuestionRow>(m, unique: true));
        Assert.Equal(ValueGenerated.Never, T<QuestionRow>(m).FindProperty("Id")!.ValueGenerated); // the client's id
        Assert.Equal(ValueGenerated.Never, T<VetoableSchemaRow>(m).FindProperty("Id")!.ValueGenerated);
    }

    [Fact]
    public void The_schema_stamp_is_seeded_only_when_the_host_creates_the_tables()
    {
        var seed = T<VetoableSchemaRow>(Model()).GetSeedData().Single();
        Assert.Equal((1, VetoableSchemaRow.Current), ((int)seed["Id"]!, (int)seed["Version"]!));
        Assert.Empty(T<VetoableSchemaRow>(Model(exclude: true)).GetSeedData());
    }

    [Fact]
    public void Delivery_times_are_stored_as_utc_ticks_and_read_back_as_utc()
    {
        var m = Model();
        foreach (var name in new[] { nameof(OutboxRow.ClaimedUntilUtc), nameof(OutboxRow.NextAttemptAtUtc) })
        {
            var c = T<OutboxRow>(m).FindProperty(name)!.GetValueConverter()!;
            var at = new DateTimeOffset(2027, 3, 1, 14, 0, 0, TimeSpan.FromHours(2));
            Assert.Equal(at.UtcTicks, c.ConvertToProvider(at));
            Assert.Null(((Func<DateTimeOffset?, long?>)c.ConvertToProviderExpression.Compile())(null));
            var back = (DateTimeOffset)c.ConvertFromProvider(at.UtcTicks)!;
            Assert.Equal((at, TimeSpan.Zero), (back, back.Offset));
            Assert.Null(((Func<long?, DateTimeOffset?>)c.ConvertFromProviderExpression.Compile())(null));
        }
    }
}
