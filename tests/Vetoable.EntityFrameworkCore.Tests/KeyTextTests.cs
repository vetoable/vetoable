using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests.Keys
{
    public enum Color { Red, Green }
    public sealed class ByGuid { public Guid Id { get; set; } }
    public sealed class ByEnumText { public Color Id { get; set; } [Sensitive] public string Secret { get; set; } = ""; }
    public sealed class ByEnum { public Color Id { get; set; } [Sensitive] public string Secret { get; set; } = ""; }
    public sealed class ByTime { public DateTimeOffset Id { get; set; } }
    public sealed class ByPair { public int Shop { get; set; } public string Code { get; set; } = ""; [Sensitive] public string Secret { get; set; } = ""; }
    public sealed class ByMoney { public decimal Id { get; set; } }

    public sealed class KeysDb(DbContextOptions<KeysDb> o) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<ByGuid>();
            b.Entity<ByEnumText>().Property(x => x.Id).HasConversion<string>();
            b.Entity<ByEnum>();
            b.Entity<ByTime>();
            b.Entity<ByPair>().HasKey(x => new { x.Shop, x.Code });
            b.Entity<ByMoney>().Property(x => x.Id).HasConversion<double>();
        }
    }
}

namespace Vetoable.EntityFrameworkCore.Tests
{
    using Keys;

    /// <summary>
    /// ADR 0016 §1, review E2-1: a record's key as a change shows it ("1048", "7,a\,b") reads back as the key's own values, whatever
    /// the key's type and converter, so a take-back, a row scope check or a lookup finds the same row.
    /// </summary>
    public class KeyTextTests
    {
        private static readonly Microsoft.EntityFrameworkCore.Metadata.IModel Model =
            new KeysDb(new DbContextOptionsBuilder<KeysDb>().UseSqlite("DataSource=:memory:").Options).Model;

        private static object?[] RoundTrip<T>(params object[] key)
        {
            var type = Model.FindEntityType(typeof(T))!;
            var props = type.FindPrimaryKey()!.Properties;
            var text = RecordKey.Join(props.Select((p, i) => DiffCapture.Format(DiffCapture.Provider(p, key[i]))).ToList());
            return RowScopeQueries.ParseKey(type, text);
        }

        [Fact]
        public void Every_key_type_reads_back_as_itself()
        {
            var id = Guid.NewGuid();
            Assert.Equal([id], RoundTrip<ByGuid>(id));
            Assert.Equal([Color.Green], RoundTrip<ByEnumText>(Color.Green));
            Assert.Equal([Color.Green], RoundTrip<ByEnum>(Color.Green));
            var at = new DateTimeOffset(2027, 3, 1, 12, 30, 0, TimeSpan.FromHours(2));
            Assert.Equal([at], RoundTrip<ByTime>(at));
            Assert.Equal([7, "a,b|c"], RoundTrip<ByPair>(7, "a,b|c"));
            Assert.Equal([12.5m], RoundTrip<ByMoney>(12.5m));
        }

        [Fact]
        public void Text_that_is_no_key_of_the_type_is_refused()
        {
            Assert.ThrowsAny<FormatException>(() => RowScopeQueries.ParseKey(Model.FindEntityType(typeof(ByGuid))!, "not-a-guid"));
            Assert.ThrowsAny<InvalidOperationException>(() => RowScopeQueries.ParseKey(Model.FindEntityType(typeof(ByEnumText))!, "Blue"));
        }

        [Fact]
        public async Task A_person_asking_about_a_row_by_a_key_that_is_none_is_told_it_is_not_there()
        {
            await using var db = new SqliteConnection("DataSource=:memory:");
            await db.OpenAsync();
            var s = new ServiceCollection();
            s.AddDbContext<KeysDb>(o => o.UseSqlite(db));
            s.AddVetoable<KeysDb>(v => v.AddRowScope<ByEnumText>(_ => x => true));
            await using var sp = s.BuildServiceProvider();
            using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<KeysDb>().Database.EnsureCreated();
            var rows = sp.GetRequiredService<IRowScopeCheck>();
            var sam = Principal.Human("sam");
            Assert.False(await rows.CanSeeRowAsync(sam, new RecordRef("ByEnumText", "Blue"), default));
            Assert.False(await rows.CanSeeRowAsync(sam, new RecordRef("ByEnumText", "Green"), default)); // a key, but no such row
            Assert.True(await rows.CanSeeRowAsync(sam, new RecordRef("ByGuid", "not-a-guid"), default)); // no scope there: nothing hidden
        }

        [Fact]
        public async Task A_key_that_is_none_or_overflows_is_answered_like_a_missing_row_by_current_and_sensitive_values()
        {
            await using var db = new SqliteConnection("DataSource=:memory:");
            await db.OpenAsync();
            var s = new ServiceCollection();
            s.AddDbContext<KeysDb>(o => o.UseSqlite(db));
            await using var sp = s.BuildServiceProvider();
            using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<KeysDb>().Database.EnsureCreated();
            var scopes = sp.GetRequiredService<IServiceScopeFactory>();
            var current = new EfCurrentValues<KeysDb>(scopes);
            SemanticModel model;
            using (var scope = sp.CreateScope())
                model = SemanticModelBuilder.Build(scope.ServiceProvider.GetRequiredService<KeysDb>().Model, new ActionRegistry([]), null, []);
            var sensitive = new EfSensitiveValues<KeysDb>(scopes, model);
            // "Blue" is no Color; the integer is past the range of the key's own type (an overflow, not a format error).
            foreach (var (entity, key) in new[] { ("ByEnumText", "Blue"), ("ByEnum", "99999999999999999999"), ("ByEnum", "Blue"), ("ByPair", "99999999999,a") })
            {
                Assert.Null(await current.ReadAsync(new RecordRef(entity, key), default));
                var cs = new ChangeSet
                {
                    Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("sam"), Initiator = InitiatorKind.Human,
                    Action = new ActionCall("a", "s", "{}"), Diff = new([new EntityChange(entity, key, ChangeKind.Modified, [])], []), Fingerprint = "f", RequiredApprovals = 1,
                    CreatedAtUtc = DateTimeOffset.UnixEpoch, ExpiresAtUtc = DateTimeOffset.UnixEpoch,
                };
                Assert.Empty(await sensitive.OfAsync(cs, default)); // like a row that is not there: nothing found, nothing thrown
            }
        }
    }
}
