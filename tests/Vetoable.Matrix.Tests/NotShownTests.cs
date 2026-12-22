using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NpgsqlTypes;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.Matrix.Tests;

/// <summary>A row with values Vetoable cannot show: a search vector, an address, a point (PostgreSQL's own types).</summary>
public sealed class Place
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Visits { get; set; }
    public NpgsqlTsVector? Search { get; set; }
    public IPAddress? From { get; set; }
    public NpgsqlPoint Spot { get; set; }
}

public sealed class PlacesDb(DbContextOptions<PlacesDb> o) : DbContext(o)
{
    public DbSet<Place> Places => Set<Place>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Place>().Property(p => p.Id).ValueGeneratedNever();
}

public sealed class PlaceActions(PlacesDb db)
{
    [AgentAction("places.visit")]
    public async Task Visit(int id) { (await db.Places.FindAsync(id))!.Visits++; await db.SaveChangesAsync(); }

    [AgentAction("places.move")]
    public async Task Move(int id, double x)
    {
        var p = (await db.Places.FindAsync(id))!;
        p.Spot = new NpgsqlPoint(x, 0);
        await db.SaveChangesAsync();
    }

    [AgentAction("places.open")]
    public async Task Open(int id)
    {
        db.Places.Add(new Place { Id = id, Name = "Harbor", Spot = new NpgsqlPoint(1, 2), Search = NpgsqlTsVector.Parse("harbor"), From = IPAddress.Loopback });
        await db.SaveChangesAsync();
    }
}

/// <summary>A SQL Server vector column: the model alone (no database), as eShop's pgvector column was.</summary>
public sealed class Doc { public int Id { get; set; } public string Title { get; set; } = ""; public Microsoft.Data.SqlTypes.SqlVector<float> Embedding { get; set; } }

public sealed class DocsDb(DbContextOptions<DocsDb> o) : DbContext(o)
{
    public DbSet<Doc> Docs => Set<Doc>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Doc>().Property(d => d.Embedding).HasColumnType("vector(3)");
}

/// <summary>ADR 0019 §1: values Vetoable cannot show are left out for agents, shown as not shown to people, and stop nothing.</summary>
[Collection("db")]
public class NotShownTests(Databases dbs)
{
    private async Task<(ServiceProvider Sp, ChangeSetService Service, ActionRegistry Registry)> Start()
    {
        var use = dbs.Fresh(Provider.Postgres);
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Vetoable:Approvers", "priya")]).Build());
        s.AddDbContext<PlacesDb>(o => use(o));
        s.AddScoped<PlaceActions>();
        s.AddVetoable<PlacesDb>(v => v.AddActions<PlaceActions>());
        var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlacesDb>();
            await db.Database.EnsureCreatedAsync();
            db.Places.Add(new Place { Id = 1, Name = "Pier", Search = NpgsqlTsVector.Parse("pier"), From = IPAddress.Parse("10.0.0.1"), Spot = new NpgsqlPoint(0, 0) });
            await db.SaveChangesAsync();
        }
        return (sp, sp.GetRequiredService<ChangeSetService>(), sp.GetRequiredService<ActionRegistry>());
    }

    [Fact]
    public async Task Agents_do_not_see_them_and_startup_says_one_line_per_field()
    {
        var (sp, _, _) = await Start();
        await using var _sp = sp;
        var place = sp.GetRequiredService<SemanticModel>().Entity("Place")!;
        Assert.Equal(["Id", "Name", "Visits"], place.Fields.Select(f => f.Name).Order());
        var notes = sp.GetRequiredService<VetoableHealth>().Notes.Where(n => n.Contains("Vetoable does not show this type")).ToList();
        Assert.Equal(3, notes.Count);
        Assert.Contains(notes, n => n.StartsWith("Place.Search (NpgsqlTsVector)"));
        Assert.Contains(notes, n => n.StartsWith("Place.From (IPAddress)"));
        Assert.Contains(notes, n => n.StartsWith("Place.Spot (NpgsqlPoint)"));
        Assert.False(sp.GetRequiredService<VetoableHealth>().Degraded);
    }

    [Fact]
    public async Task A_change_that_leaves_them_alone_does_not_mention_them()
    {
        var (sp, service, registry) = await Start();
        await using var _sp = sp;
        var cs = await service.ProposeAsync(registry.Call("places.visit", new { id = 1 }), Principal.Human("sam"), InitiatorKind.Human);
        Assert.Equal(["Visits"], Assert.Single(cs.Diff.Changes).Fields.Select(f => f.Field));
    }

    [Fact]
    public async Task A_changed_value_is_shown_as_changed_and_the_change_applies()
    {
        var (sp, service, registry) = await Start();
        await using var _sp = sp;
        var cs = await service.ProposeAsync(registry.Call("places.move", new { id = 1, x = 5.0 }), Principal.Human("sam"), InitiatorKind.Human);
        var spot = Assert.Single(Assert.Single(cs.Diff.Changes).Fields);
        Assert.Equal(("Spot", "(not shown: type NpgsqlPoint)", "(changed, not shown: type NpgsqlPoint)"), (spot.Field, spot.Before, spot.After));
        await service.ApproveAsync(cs.Id, Principal.Human("priya"));
        Assert.Equal(ChangeSetStatus.Applied, (await service.ApplyAsync(cs.Id, Principal.Human("priya"))).Status);
        using var scope = sp.CreateScope();
        Assert.Equal(new NpgsqlPoint(5, 0), (await scope.ServiceProvider.GetRequiredService<PlacesDb>().Places.SingleAsync()).Spot);
        // Taking it back would write a value nobody saw: refused, by hand instead (ADR 0009 §3).
        var revert = await Record.ExceptionAsync(() => service.ProposeRevertAsync(cs.Id, Principal.Human("priya")));
        Assert.Contains("does not show", revert?.Message);
    }

    [Fact]
    public async Task A_new_row_shows_each_of_them_as_not_shown()
    {
        var (sp, service, registry) = await Start();
        await using var _sp = sp;
        var cs = await service.ProposeAsync(registry.Call("places.open", new { id = 2 }), Principal.Human("sam"), InitiatorKind.Human);
        var fields = Assert.Single(cs.Diff.Changes).Fields.ToDictionary(f => f.Field, f => f.After);
        Assert.Equal("(not shown: type IPAddress)", fields["From"]);
        Assert.Equal("(not shown: type NpgsqlTsVector)", fields["Search"]);
        Assert.Equal("Harbor", fields["Name"]);
    }

    [Fact]
    public async Task A_vector_column_stops_nothing()
    {
        var s = new ServiceCollection();
        s.AddDbContext<DocsDb>(o => o.UseSqlServer("Server=nowhere;Database=docs;TrustServerCertificate=true"));
        s.AddVetoable<DocsDb>();
        await using var sp = s.BuildServiceProvider();
        var doc = sp.GetRequiredService<SemanticModel>().Entity("Doc")!; // the model alone: no database is asked
        Assert.DoesNotContain(doc.Fields, f => f.Name == "Embedding");
        Assert.Contains(sp.GetRequiredService<VetoableHealth>().Notes, n => n.StartsWith("Doc.Embedding (SqlVector)"));
    }
}
