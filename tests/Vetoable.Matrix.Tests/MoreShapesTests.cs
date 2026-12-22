using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

public abstract class XAnimal { public int Id { get; set; } public string Name { get; set; } = ""; }
public sealed class XDog : XAnimal { public string Breed { get; set; } = ""; }
public abstract class XVehicle { public Guid Id { get; set; } public string Plate { get; set; } = ""; }
public sealed class XCar : XVehicle { public int Seats { get; set; } }
public sealed class XDoc { public int Id { get; set; } public string Title { get; set; } = ""; public XDocBody Body { get; set; } = null!; }
public sealed class XDocBody { public int Id { get; set; } public string Text { get; set; } = ""; }
public sealed class XPerson { public int Id { get; set; } public string Name { get; set; } = ""; public string Phone { get; set; } = ""; }
public sealed class XTicket { public int Id { get; set; } public string Subject { get; set; } = ""; }

/// <summary>Matrix B10 (TPT, TPC), B19 (table splitting), B20 (entity splitting), C6 (HiLo).</summary>
public sealed class MoreShapesDb(DbContextOptions<MoreShapesDb> o) : DbContext(o)
{
    public static bool HiLo;
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<XAnimal>().UseTptMappingStrategy().ToTable("Animals");
        b.Entity<XDog>().ToTable("Dogs");
        b.Entity<XVehicle>().UseTpcMappingStrategy();
        b.Entity<XCar>().ToTable("Cars");
        b.Entity<XDoc>().ToTable("Docs").HasOne(d => d.Body).WithOne().HasForeignKey<XDocBody>(x => x.Id);
        b.Entity<XDocBody>().ToTable("Docs");
        b.Entity<XPerson>(p => p.SplitToTable("PersonContacts", t => t.Property(x => x.Phone)));
        if (HiLo && Database.IsSqlServer()) SqlServerPropertyBuilderExtensions.UseHiLo(b.Entity<XTicket>().Property(t => t.Id), "ticket_hilo");
        if (HiLo && Database.IsNpgsql()) NpgsqlPropertyBuilderExtensions.UseHiLo(b.Entity<XTicket>().Property(t => t.Id), "ticket_hilo");
        b.AddVetoable();
    }
}

public sealed class MoreShapesActions(MoreShapesDb db)
{
    [AgentAction("x.dog_new")] public async Task DogNew(string name, CancellationToken ct) { db.Add(new XDog { Name = name, Breed = "corgi" }); await db.SaveChangesAsync(ct); }
    [AgentAction("x.dog_rename")] public async Task DogRename(int id, string name, string breed, CancellationToken ct) { var d = await db.Set<XDog>().SingleAsync(x => x.Id == id, ct); d.Name = name; d.Breed = breed; await db.SaveChangesAsync(ct); }
    [AgentAction("x.dog_delete")] public async Task DogDelete(int id, CancellationToken ct) { db.Remove(await db.Set<XDog>().SingleAsync(x => x.Id == id, ct)); await db.SaveChangesAsync(ct); }
    [AgentAction("x.car_new")] public async Task CarNew(string plate, CancellationToken ct) { db.Add(new XCar { Plate = plate, Seats = 4 }); await db.SaveChangesAsync(ct); }
    [AgentAction("x.doc_new")] public async Task DocNew(string title, CancellationToken ct) { db.Add(new XDoc { Title = title, Body = new XDocBody { Text = "body" } }); await db.SaveChangesAsync(ct); }
    [AgentAction("x.doc_body")] public async Task DocBody(int id, string text, CancellationToken ct) { (await db.Set<XDoc>().Include(d => d.Body).SingleAsync(d => d.Id == id, ct)).Body.Text = text; await db.SaveChangesAsync(ct); }
    [AgentAction("x.person_new")] public async Task PersonNew(string name, string phone, CancellationToken ct) { db.Add(new XPerson { Name = name, Phone = phone }); await db.SaveChangesAsync(ct); }
    [AgentAction("x.person_phone")] public async Task PersonPhone(int id, string phone, CancellationToken ct) { (await db.Set<XPerson>().SingleAsync(x => x.Id == id, ct)).Phone = phone; await db.SaveChangesAsync(ct); }
    [AgentAction("x.ticket_new")] public async Task TicketNew(string subject, CancellationToken ct) { db.Add(new XTicket { Subject = subject }); db.Add(new XTicket { Subject = subject + "2" }); await db.SaveChangesAsync(ct); }
}

[Collection("db")]
public class MoreShapesTests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private sealed class Host : IAsyncDisposable
    {
        public required ServiceProvider Services;
        public ChangeSetService V => Services.GetRequiredService<ChangeSetService>();
        public ActionRegistry Actions => Services.GetRequiredService<ActionRegistry>();
        public T Query<T>(Func<MoreShapesDb, T> f) { using var s = Services.CreateScope(); return f(s.ServiceProvider.GetRequiredService<MoreShapesDb>()); }
        public async ValueTask DisposeAsync() { Query(db => db.Database.ForCleanup().EnsureDeleted()); await Services.DisposeAsync(); }
    }

    private Host Make(Provider p, bool hilo = false)
    {
        MoreShapesDb.HiLo = hilo;
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddDbContext<MoreShapesDb>(o => { use(o); o.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, HiLoKey>(); });
        s.AddScoped<MoreShapesActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<MoreShapesDb>(v => v.AddActions<MoreShapesActions>());
        var h = new Host { Services = s.BuildServiceProvider() };
        h.Query(db => db.Database.EnsureCreated());
        return h;
    }

    private sealed class HiLoKey : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), MoreShapesDb.HiLo, context.Database.ProviderName, designTime);
    }

    private static async Task<ChangeSet> Apply(Host h, string action, object args)
    {
        var cs = await h.V.ProposeAsync(h.Actions.Call(action, args), Jordan, InitiatorKind.Human);
        var done = await h.V.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{action}: {done.Status} {done.StatusReason}");
        return cs;
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task TPT_rows_in_two_tables_apply_and_count_B10(Provider p)
    {
        await using var h = Make(p);
        await Apply(h, "x.dog_new", new { name = "rex" });
        var id = h.Query(db => db.Set<XDog>().Single().Id);
        await Apply(h, "x.dog_rename", new { id, name = "max", breed = "pug" }); // one row in each table
        Assert.Equal(("max", "pug"), h.Query(db => db.Set<XDog>().Select(d => new { d.Name, d.Breed }).AsEnumerable().Select(d => (d.Name, d.Breed)).Single()));
        await Apply(h, "x.dog_delete", new { id });
        Assert.Equal(0, h.Query(db => db.Set<XAnimal>().Count()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task TPC_row_applies_B10(Provider p)
    {
        await using var h = Make(p);
        await Apply(h, "x.car_new", new { plate = "AA1" });
        Assert.Equal("AA1", h.Query(db => db.Set<XCar>().Single().Plate));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Table_splitting_shows_both_entities_of_one_row_B19(Provider p)
    {
        await using var h = Make(p);
        await Apply(h, "x.doc_new", new { title = "t" });
        var id = h.Query(db => db.Set<XDoc>().Single().Id);
        var cs = await Apply(h, "x.doc_body", new { id, text = "new" });
        Assert.Contains(cs.Diff.Changes, c => c.Entity == "XDocBody" && c.Fields.Any(f => f is { Field: "Text", Before: "body", After: "new" }));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Entity_splitting_counts_the_row_in_each_table_B20(Provider p)
    {
        await using var h = Make(p);
        await Apply(h, "x.person_new", new { name = "ann", phone = "1" });
        var id = h.Query(db => db.Set<XPerson>().Single().Id);
        var cs = await Apply(h, "x.person_phone", new { id, phone = "2" });
        Assert.Contains(cs.Diff.Changes.Single().Fields, f => f is { Field: "Phone", Before: "1", After: "2" });
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)] // SQLite has no sequences
    public async Task HiLo_keys_are_placeholders_and_sequence_reads_are_allowed_C6(Provider p)
    {
        await using var h = Make(p, hilo: true);
        var cs = await Apply(h, "x.ticket_new", new { subject = "s" });
        Assert.All(cs.Diff.Changes, c => Assert.StartsWith("+", c.Key));
        Assert.Equal(2, h.Query(db => db.Set<XTicket>().Count()));
    }
}

/// <summary>Matrix A15: writes through stored procedures are refused at startup.</summary>
public sealed class SprocDb(DbContextOptions<SprocDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<XTicket>().InsertUsingStoredProcedure("ins_ticket", s => s.HasParameter(t => t.Subject).HasResultColumn(t => t.Id));
        b.AddVetoable();
    }
}

public sealed class SprocActions(SprocDb db)
{
    [AgentAction("sp.ticket")] public async Task Ticket(CancellationToken ct) { db.Add(new XTicket { Subject = "s" }); await db.SaveChangesAsync(ct); }
}

[Collection("db")]
public class StoredProcedureTests(Databases dbs)
{
    [Fact]
    public async Task Writes_through_stored_procedures_stop_startup_A15()
    {
        var use = dbs.Fresh(Provider.SqlServer);
        var s = new ServiceCollection();
        s.AddDbContext<SprocDb>(o => use(o));
        s.AddScoped<SprocActions>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<SprocDb>(v => v.AddActions<SprocActions>());
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<SprocDb>().Database.EnsureCreated();
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vetoable.ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call("sp.ticket", new { }), Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Contains("stored procedures", ex.Message);
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<SprocDb>().Database.ForCleanup().EnsureDeleted();
    }
}
