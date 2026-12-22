using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

public enum Shift { Night, Day = 5, Evening = 9 }
public enum Grade { Bronze, Silver, Gold }

/// <summary>A key with an enum stored as a number (EF Core's default).</summary>
public sealed class Roster
{
    public Shift Shift { get; set; }
    public int Desk { get; set; }
    public string Site { get; set; } = "";
    public Grade Grade { get; set; }
    [Sensitive] public Grade Clearance { get; set; }
}

/// <summary>A key with an enum stored as its name.</summary>
public sealed class RosterByName
{
    public Shift Shift { get; set; }
    public int Desk { get; set; }
    public string Site { get; set; } = "";
}

public sealed class RosterDb(DbContextOptions<RosterDb> o) : DbContext(o)
{
    public DbSet<Roster> Rosters => Set<Roster>();
    public DbSet<RosterByName> RostersByName => Set<RosterByName>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Roster>().HasKey(r => new { r.Shift, r.Desk });
        b.Entity<RosterByName>().HasKey(r => new { r.Shift, r.Desk });
        b.Entity<RosterByName>().Property(r => r.Shift).HasConversion<string>();
    }
}

/// <summary>An app whose records have an enum in their key: stored as a number, and stored as its name.</summary>
public sealed class RosterApp : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    public ServiceProvider Services { get; }

    public RosterApp(Action<IServiceCollection>? extra = null)
    {
        _connection.Open();
        var s = new ServiceCollection();
        s.AddDbContext<RosterDb>(o => o.UseSqlite(_connection));
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<RosterDb>(v =>
        {
            v.AddAgentProfile("agent:mcp", []);
            v.AddRowScope<Roster>(p => r => r.Site == "ON");
            v.AddRowScope<RosterByName>(p => r => r.Site == "ON");
        });
        extra?.Invoke(s);
        Services = s.BuildServiceProvider();
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RosterDb>();
        db.Database.EnsureCreated();
        db.Rosters.Add(new Roster { Shift = Shift.Day, Desk = 1, Site = "ON", Grade = Grade.Silver, Clearance = Grade.Gold });
        db.Rosters.Add(new Roster { Shift = Shift.Evening, Desk = 2, Site = "QC", Grade = Grade.Bronze, Clearance = Grade.Gold });
        db.RostersByName.Add(new RosterByName { Shift = Shift.Day, Desk = 1, Site = "ON" });
        db.RostersByName.Add(new RosterByName { Shift = Shift.Evening, Desk = 2, Site = "QC" });
        db.SaveChanges();
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await _connection.DisposeAsync();
    }
}

/// <summary>
/// A record's key is written by the change as the database stores it ("5,1") and by a row an agent's tool answered with enums by
/// name ("Day,1"). Both name the same row: the row scope answers for both, and what is stored does not change.
/// </summary>
public class EnumKeyTests
{
    [Theory]
    [InlineData("Roster", "5,1", true)]        // as the change writes it: the stored number
    [InlineData("Roster", "Day,1", true)]      // as a row of a tool's answer says it: the name
    [InlineData("Roster", "9,2", false)]       // outside the scope, either way
    [InlineData("Roster", "Evening,2", false)]
    [InlineData("Roster", "Noon,1", false)]    // no such name: not a key
    [InlineData("Roster", "day,1", false)]     // names are exact
    [InlineData("Roster", "Day\\, Night,1", false)] // one name, not a list of them
    [InlineData("RosterByName", "Day,1", true)]
    [InlineData("RosterByName", "Evening,2", false)]
    public async Task A_key_with_an_enum_names_the_row_by_number_and_by_name(string entity, string key, bool seen)
    {
        await using var app = new RosterApp();
        var rows = app.Services.GetRequiredService<IRowScopeCheck>();
        Assert.Equal(seen, await rows.CanSeeRowAsync(Principal.Human("jordan"), new RecordRef(entity, key), default));
    }

    [Fact]
    public async Task The_name_and_the_number_are_the_same_key_and_the_stored_value_is_the_number()
    {
        await using var app = new RosterApp();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RosterDb>();
        var type = db.Model.FindEntityType(typeof(Roster))!;

        Assert.Equal([Shift.Day, 1], RowScopeQueries.ParseKey(type, "Day,1"));
        Assert.Equal([Shift.Day, 1], RowScopeQueries.ParseKey(type, "5,1"));
        Assert.Throws<FormatException>(() => RowScopeQueries.ParseKey(type, "Noon,1"));
        Assert.Equal(5L, db.Database.SqlQueryRaw<long>("SELECT Shift AS Value FROM Rosters WHERE Desk = 1").AsEnumerable().Single());

        var query = app.Services.GetRequiredService<IVetoableQuery>();
        Assert.Equal("ON", (await query.GetAsync("Roster", "Day,1", null, default))!["Site"]);
        Assert.Equal("ON", (await query.GetAsync("Roster", "5,1", null, default))!["Site"]);
    }
}
