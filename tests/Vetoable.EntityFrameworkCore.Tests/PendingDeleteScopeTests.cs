using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

public sealed class Crate
{
    public int Id { get; set; }
    public string Region { get; set; } = "";
    public DateOnly Packed { get; set; }
    [Stamped(StampKind.Person)] public string? TouchedBy { get; set; }
}

/// <summary>A crate has a tenant the class does not show: a shadow column, as multi-tenant frameworks add one.</summary>
public sealed class CrateDb(DbContextOptions<CrateDb> options) : DbContext(options)
{
    public DbSet<Crate> Crates => Set<Crate>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Crate>().Property(c => c.Id).ValueGeneratedNever();
        b.Entity<Crate>().Property<string>("TenantId");
        b.AddVetoable();
    }
}

public sealed class CrateActions(CrateDb db)
{
    [AgentAction("crates.scrap", Description = "Scrap a crate")]
    public async Task Scrap(int id, CancellationToken ct)
    {
        db.Remove(await db.Crates.SingleAsync(c => c.Id == id, ct));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// ADR 0006 (review of the grid's follow-up): a delete that still waits is about a row that is there, so the database answers for it,
/// whatever shape the scope has. Judging the "before" image in memory is only for a row that is gone or was replaced, and there only a
/// clear "no" hides. Crate 7 is tenant ON's, crate 8 tenant QC's; Priya is of ON, Nora of QC.
/// </summary>
public class PendingDeleteScopeTests
{
    private static readonly Principal Priya = Principal.Human("priya"), Nora = Principal.Human("nora"), Sam = Principal.Human("sam");

    private static string? Tenant(Principal p) => p.Id switch { "priya" => "ON", "nora" => "QC", _ => null };

    public static TheoryData<string> Shapes => new() { "shadow column", "database function", "DateOnly column", "stamped column" };

    private static System.Linq.Expressions.Expression<Func<Crate, bool>> Scope(string shape, Principal p)
    {
        if (Tenant(p) is not { } t) return _ => true;
        var day = t == "ON" ? new DateOnly(2026, 1, 1) : new DateOnly(2026, 2, 2);
        return shape switch
        {
            "shadow column" => c => EF.Property<string>(c, "TenantId") == t, // no object can hold it
            "database function" => c => EF.Functions.Like(c.Region, t + "%"), // only the database runs it
            "DateOnly column" => c => c.Packed == day, // a value the diff's text is not read back into
            _ => c => c.TouchedBy == t, // a stamped column: the waiting diff holds "(set when applied)" for it
        };
    }

    private static async Task<(ServiceProvider Sp, SqliteConnection Db)> Start(string shape)
    {
        var db = new SqliteConnection("DataSource=:memory:");
        db.Open();
        var services = new ServiceCollection();
        services.AddDbContext<CrateDb>(o => o.UseSqlite(db));
        services.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        services.AddScoped<CrateActions>();
        services.AddVetoable<CrateDb>(v => { v.AddActions<CrateActions>().AddRowScope<Crate>(p => Scope(shape, p)); v.Options = v.Options with { AutoApplyOnFinalApproval = false }; });
        var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var ctx = scope.ServiceProvider.GetRequiredService<CrateDb>();
        await ctx.Database.EnsureCreatedAsync();
        foreach (var (id, tenant, day) in new[] { (7, "ON", new DateOnly(2026, 1, 1)), (8, "QC", new DateOnly(2026, 2, 2)) })
        {
            var crate = new Crate { Id = id, Region = tenant, Packed = day, TouchedBy = tenant };
            ctx.Add(crate);
            ctx.Entry(crate).Property("TenantId").CurrentValue = tenant;
        }
        await ctx.SaveChangesAsync();
        return (sp, db);
    }

    private static Task<ChangeSet> Scrap(ServiceProvider sp, int id) =>
        sp.GetRequiredService<ChangeSetService>().ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call("crates.scrap", new { id }), Sam, InitiatorKind.Human);

    [Theory, MemberData(nameof(Shapes))]
    public async Task A_delete_that_waits_is_seen_and_approved_by_its_tenant_whatever_shape_the_scope_has(string shape)
    {
        var (sp, db) = await Start(shape);
        await using var _ = sp; using var __ = db;
        var service = sp.GetRequiredService<ChangeSetService>();
        var (mine, theirs) = (await Scrap(sp, 7), await Scrap(sp, 8));
        Assert.True(await service.SeesEveryRowAsync(Priya, mine)); // before: hidden from every scoped approver - the in-memory check could not say
        Assert.False(await service.SeesEveryRowAsync(Priya, theirs)); // the database's "no" stands
        Assert.True(await service.SeesEveryRowAsync(Nora, theirs));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ApproveAsync(theirs.Id, Priya));
        Assert.Equal(ChangeSetStatus.Approved, (await service.ApproveAsync(mine.Id, Priya)).Status);
        var applied = await service.ApplyAsync(mine.Id, Priya);
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        // Gone: only what the change holds is left, and what cannot be judged from it stays hidden (written limit) - never shown to the other tenant.
        Assert.False(await service.SeesEveryRowAsync(Nora, applied));
        Assert.True(await service.SeesEveryRowAsync(Sam, applied)); // no restriction for Sam
    }

    [Fact]
    public async Task A_later_row_under_the_old_key_shows_nobody_another_tenants_delete_when_the_old_row_can_be_judged()
    {
        var db = new SqliteConnection("DataSource=:memory:");
        db.Open();
        var services = new ServiceCollection();
        services.AddDbContext<CrateDb>(o => o.UseSqlite(db));
        services.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        services.AddScoped<CrateActions>();
        services.AddVetoable<CrateDb>(v => v.AddActions<CrateActions>().AddRowScope<Crate>(p => Tenant(p) is { } t ? c => c.Region == t : c => true));
        await using var sp = services.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CrateDb>();
            await ctx.Database.EnsureCreatedAsync();
            ctx.Add(new Crate { Id = 8, Region = "QC" });
            await ctx.SaveChangesAsync();
        }
        var service = sp.GetRequiredService<ChangeSetService>();
        var waiting = await Scrap(sp, 8);
        Assert.True(await service.SeesEveryRowAsync(Nora, waiting)); // the row it will delete is there and hers
        var scrapped = await service.ApproveAsync(waiting.Id, Nora); // applied: the row is gone
        Assert.True(await service.SeesEveryRowAsync(Nora, scrapped)); // judged by what it was
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CrateDb>();
            ctx.Add(new Crate { Id = 8, Region = "ON" }); // tenant ON makes a crate 8 of its own
            await ctx.SaveChangesAsync();
        }
        scrapped = (await sp.GetRequiredService<IChangeSetStore>().GetAsync(scrapped.Id, default))!; // read again: an answer is kept for a moment per read of a suggestion
        Assert.False(await service.SeesEveryRowAsync(Priya, scrapped)); // her new row does not show her QC's delete: the old row says a clear "no"
        Assert.False(await service.SeesEveryRowAsync(Nora, scrapped)); // and the row there now is not Nora's
        db.Dispose();
    }

    [Fact]
    public async Task A_waiting_delete_of_a_row_that_changed_since_is_hidden_from_scoped_approvers_when_the_old_one_cannot_be_judged()
    {
        var (sp, db) = await Start("shadow column");
        await using var _ = sp; using var __ = db;
        var service = sp.GetRequiredService<ChangeSetService>();
        var (mine, theirs) = (await Scrap(sp, 7), await Scrap(sp, 8));
        Assert.True(await service.SeesEveryRowAsync(Priya, mine)); // the row it recorded is the row that is there
        using (var scope = sp.CreateScope()) // both crates are repacked meanwhile: neither row holds what the suggestions recorded any more
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CrateDb>();
            foreach (var crate in ctx.Crates) crate.Packed = new DateOnly(2026, 3, 3);
            await ctx.SaveChangesAsync();
        }
        var store = sp.GetRequiredService<IChangeSetStore>();
        (mine, theirs) = ((await store.GetAsync(mine.Id, default))!, (await store.GetAsync(theirs.Id, default))!);
        // Not the row the change recorded, and the old row cannot be judged in memory (a shadow tenant): hidden - it can only end out of date.
        Assert.False(await service.SeesEveryRowAsync(Priya, mine));
        Assert.False(await service.SeesEveryRowAsync(Priya, theirs));
        Assert.False(await service.SeesEveryRowAsync(Nora, theirs));
        Assert.True(await service.MaySeeAsync(Sam, mine)); // the one who asked still sees it
    }

    [Fact]
    public async Task A_later_row_under_the_old_key_shows_nobody_a_delete_whose_row_cannot_be_judged()
    {
        var (sp, db) = await Start("shadow column");
        await using var _ = sp; using var __ = db;
        var service = sp.GetRequiredService<ChangeSetService>();
        var waiting = await Scrap(sp, 8); // QC's crate
        await service.ApproveAsync(waiting.Id, Nora);
        var scrapped = await service.ApplyAsync(waiting.Id, Nora);
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CrateDb>();
            var crate = new Crate { Id = 8, Region = "ON" }; // tenant ON makes a crate 8 of its own
            ctx.Add(crate);
            ctx.Entry(crate).Property("TenantId").CurrentValue = "ON";
            await ctx.SaveChangesAsync();
        }
        scrapped = (await sp.GetRequiredService<IChangeSetStore>().GetAsync(scrapped.Id, default))!;
        Assert.False(await service.SeesEveryRowAsync(Priya, scrapped)); // before: the row that is there answered alone, and it is hers
        Assert.False(await service.MaySeeAsync(Priya, scrapped));
    }
}
