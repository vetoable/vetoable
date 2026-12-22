using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>A domain entity: soft delete behind a global query filter, a non-public constructor (as ABP's aggregate roots have).</summary>
public sealed class Widget
{
    private Widget() { }
    public Widget(int id, string name) { Id = id; Name = name; }
    public int Id { get; private set; }
    public string Name { get; set; } = "";
    public bool IsDeleted { get; set; }
}

public sealed class DomainDb(DbContextOptions<DomainDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Widget>().Property(w => w.Id).ValueGeneratedNever();
        b.Entity<Widget>().HasQueryFilter(w => !w.IsDeleted);
        b.AddVetoable();
    }
}

public sealed class DomainActions(DomainDb db)
{
    [AgentAction("widgets.soft_delete")]
    public async Task SoftDelete(int id, CancellationToken ct = default)
    {
        (await db.Set<Widget>().SingleAsync(w => w.Id == id, ct)).IsDeleted = true;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("widgets.hard_delete")]
    public async Task HardDelete(int id, CancellationToken ct = default)
    {
        db.Remove(await db.Set<Widget>().SingleAsync(w => w.Id == id, ct));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>ADR 0009 §3, trial 2: a soft-deleted row and an entity with a private constructor can be taken back.</summary>
public class TakeBackDomainEntitiesTests
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private static async Task<(ServiceProvider App, SqliteConnection Db)> Start()
    {
        var db = new SqliteConnection("DataSource=:memory:");
        await db.OpenAsync();
        var s = new ServiceCollection();
        s.AddDbContext<DomainDb>(o => o.UseSqlite(db));
        s.AddScoped<DomainActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<DomainDb>(v => v.AddActions<DomainActions>());
        var app = s.BuildServiceProvider();
        using var scope = app.CreateScope();
        var ctx = scope.ServiceProvider.GetRequiredService<DomainDb>();
        ctx.Database.EnsureCreated();
        ctx.Add(new Widget(1, "gear"));
        ctx.SaveChanges();
        return (app, db);
    }

    private static async Task<ChangeSet> Apply(ServiceProvider app, string action, object args)
    {
        var svc = app.GetRequiredService<ChangeSetService>();
        var cs = await svc.ProposeAsync(app.GetRequiredService<ActionRegistry>().Call(action, args), Jordan, InitiatorKind.Human);
        return await svc.ApproveAsync(cs.Id, Priya);
    }

    private static async Task<ChangeSet> TakeBack(ServiceProvider app, ChangeSet original)
    {
        var svc = app.GetRequiredService<ChangeSetService>();
        var revert = await svc.ProposeRevertAsync(original.Id, Jordan);
        return await svc.ApproveAsync(revert.Id, Priya);
    }

    private static T Read<T>(ServiceProvider app, Func<DomainDb, T> f) { using var scope = app.CreateScope(); return f(scope.ServiceProvider.GetRequiredService<DomainDb>()); }

    [Fact]
    public async Task A_soft_deleted_row_is_found_past_the_query_filter_and_comes_back()
    {
        var (app, db) = await Start();
        await using var _ = db;
        await using var __ = app;
        var deleted = await Apply(app, "widgets.soft_delete", new { id = 1 });
        Assert.Equal(ChangeSetStatus.Applied, deleted.Status);
        Assert.Empty(Read(app, c => c.Set<Widget>().ToList())); // hidden by the filter
        var back = await TakeBack(app, deleted);
        Assert.True(back.Status == ChangeSetStatus.Applied, $"{back.Status} {back.StatusReason}");
        Assert.Equal("gear", Read(app, c => c.Set<Widget>().Single()).Name);
    }

    [Fact]
    public async Task A_hard_deleted_row_of_an_entity_with_a_private_constructor_is_put_back()
    {
        var (app, db) = await Start();
        await using var _ = db;
        await using var __ = app;
        var deleted = await Apply(app, "widgets.hard_delete", new { id = 1 });
        Assert.Empty(Read(app, c => c.Set<Widget>().IgnoreQueryFilters().ToList()));
        var back = await TakeBack(app, deleted);
        Assert.True(back.Status == ChangeSetStatus.Applied, $"{back.Status} {back.StatusReason}");
        Assert.Equal("gear", Read(app, c => c.Set<Widget>().Single()).Name);
    }
}
