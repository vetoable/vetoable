using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests.Depth
{
    public sealed class Client { public int Id { get; set; } [Sensitive] public string Email { get; set; } = ""; }
    public sealed class Sale { public int Id { get; set; } public int ClientId { get; set; } [Sensitive] public string Card { get; set; } = ""; }
    public sealed class SaleLine { public int Id { get; set; } public int SaleId { get; set; } public string Sku { get; set; } = ""; }
    public sealed class Part { public int Id { get; set; } public int SaleLineId { get; set; } [Sensitive] public string Serial { get; set; } = ""; }

    public sealed class DepthDb(DbContextOptions<DepthDb> o) : DbContext(o)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            b.Entity<Client>().Property(x => x.Id).ValueGeneratedNever();
            b.Entity<Sale>().Property(x => x.Id).ValueGeneratedNever();
            b.Entity<SaleLine>().Property(x => x.Id).ValueGeneratedNever();
            b.Entity<Part>().Property(x => x.Id).ValueGeneratedNever();
            b.Entity<Sale>().HasOne<Client>().WithMany().HasForeignKey(x => x.ClientId);
            b.Entity<SaleLine>().HasOne<Sale>().WithMany().HasForeignKey(x => x.SaleId);
            b.Entity<Part>().HasOne<SaleLine>().WithMany().HasForeignKey(x => x.SaleLineId);
        }
    }
}

namespace Vetoable.EntityFrameworkCore.Tests
{
    using Depth;

    /// <summary>
    /// ADR 0016 §11: the sensitive values around a change - its own, and those of the rows it touches and the records they refer
    /// to, two steps out and no further. A row the change creates is not read; the records it names are, one step in.
    /// </summary>
    public class SensitiveDepthTests
    {
        private static async Task<(ISensitiveValues Values, ServiceProvider Sp, SqliteConnection Db)> Make()
        {
            var db = new SqliteConnection("DataSource=:memory:");
            await db.OpenAsync();
            var s = new ServiceCollection();
            s.AddDbContext<DepthDb>(o => o.UseSqlite(db));
            var sp = s.BuildServiceProvider();
            using (var scope = sp.CreateScope())
            {
                var ctx = scope.ServiceProvider.GetRequiredService<DepthDb>();
                ctx.Database.EnsureCreated();
                ctx.Add(new Client { Id = 1, Email = "ann@x.test" });
                ctx.Add(new Sale { Id = 2, ClientId = 1, Card = "4111" });
                ctx.Add(new SaleLine { Id = 3, SaleId = 2, Sku = "S" });
                ctx.Add(new Part { Id = 4, SaleLineId = 3, Serial = "SN-9" });
                ctx.SaveChanges();
            }
            SemanticModel model;
            using (var scope = sp.CreateScope())
                model = SemanticModelBuilder.Build(scope.ServiceProvider.GetRequiredService<DepthDb>().Model, new ActionRegistry([]), null, []);
            return (new EfSensitiveValues<DepthDb>(sp.GetRequiredService<IServiceScopeFactory>(), model), sp, db);
        }

        private static ChangeSet Cs(Diff diff, Diff? applied = null) => new()
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("sam"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("a", "s", "{}"), Diff = diff, Fingerprint = "f", RequiredApprovals = 1,
            CreatedAtUtc = DateTimeOffset.UnixEpoch, ExpiresAtUtc = DateTimeOffset.UnixEpoch, AppliedDiff = applied,
        };

        private static Diff D(string entity, string key, ChangeKind kind, params FieldChange[] fields) => new([new EntityChange(entity, key, kind, fields)], []);

        [Fact]
        public async Task A_changed_row_brings_its_own_and_two_steps_of_referred_records()
        {
            var (values, sp, db) = await Make();
            await using var _ = sp; await using var __ = db;
            Assert.Equal(["4111", "ann@x.test"], (await values.OfAsync(Cs(D("SaleLine", "3", ChangeKind.Modified, new FieldChange("Sku", "S", "T"))), default)).Order());
            Assert.Equal(["4111", "SN-9"], (await values.OfAsync(Cs(D("Part", "4", ChangeKind.Modified, new FieldChange("SaleLineId", "3", "3"))), default)).Order());
            Assert.Empty(await values.OfAsync(Cs(D("SaleLine", "99", ChangeKind.Modified)), default));
            Assert.Empty(await values.OfAsync(Cs(D("SaleLine", "not-a-key", ChangeKind.Modified)), default));
        }

        [Fact]
        public async Task A_new_row_brings_the_records_it_names_one_step_in_and_its_own_new_values()
        {
            var (values, sp, db) = await Make();
            await using var _ = sp; await using var __ = db;
            Assert.Equal(["4111", "ann@x.test"], (await values.OfAsync(Cs(D("SaleLine", "+1", ChangeKind.Added, new FieldChange("SaleId", null, "2"))), default)).Order());
            Assert.Equal(["4111", "SN-1"], (await values.OfAsync(Cs(D("Part", "+1", ChangeKind.Added, new FieldChange("SaleLineId", null, "3"), new FieldChange("Serial", null, "SN-1"))), default)).Order());
            Assert.Empty(await values.OfAsync(Cs(D("SaleLine", "+2", ChangeKind.Added, new FieldChange("SaleId", null, "+1"))), default));
        }

        [Fact]
        public async Task The_applied_diff_is_read_before_the_proposed_one_with_both_sides_of_a_sensitive_field()
        {
            var (values, sp, db) = await Make();
            await using var _ = sp; await using var __ = db;
            var proposed = D("Client", "+1", ChangeKind.Added, new FieldChange("Email", null, "new@x.test"));
            var applied = D("Client", "1", ChangeKind.Modified, new FieldChange("Email", "old@x.test", "ann@x.test"));
            Assert.Equal(["ann@x.test", "old@x.test"], (await values.OfAsync(Cs(proposed, applied), default)).Order());
            Assert.Equal(["new@x.test"], await values.OfAsync(Cs(proposed), default));
        }
    }
}
