using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0019 §2: build-time OpenAPI and the EF tools build the host without a database; Vetoable stays quiet there and checks
/// the model when the app really starts. The hosted services are started the way a host starts them, in order.
/// </summary>
public class DesignTimeTests
{
    private static async Task StartAsync(IServiceProvider sp)
    {
        foreach (var hosted in sp.GetServices<IHostedService>()) await hosted.StartAsync(default);
    }

    [Theory]
    [InlineData("GetDocument.Insider", false, null, true)]
    [InlineData("ef", false, null, true)]
    [InlineData("dotnet-ef", false, null, true)]
    [InlineData("Catalog.API", true, null, true)]  // EF.IsDesignTime
    [InlineData("Catalog.API", false, "1", true)]
    [InlineData("Catalog.API", false, "true", true)]
    [InlineData("Catalog.API", false, null, false)]
    [InlineData("testhost", false, "0", false)]
    [InlineData(null, false, null, false)]
    public void Design_time_hosts_are_known(string? entry, bool ef, string? variable, bool expected) =>
        Assert.Equal(expected, VetoableDesignTime.Detect(entry, ef, variable));

    [Fact]
    public async Task A_design_time_host_without_a_database_provider_starts()
    {
        var s = new ServiceCollection();
        s.AddDbContext<ShopDb>(); // eShop registers its context this way when it builds the OpenAPI document
        s.AddVetoable<ShopDb>();
        await using var sp = s.BuildServiceProvider();
        VetoableDesignTime.Override.Value = true;
        try { await StartAsync(sp); }
        finally { VetoableDesignTime.Override.Value = null; }
    }

    [Fact]
    public async Task The_same_host_at_a_real_start_says_what_is_missing()
    {
        var s = new ServiceCollection();
        s.AddDbContext<ShopDb>();
        s.AddVetoable<ShopDb>();
        await using var sp = s.BuildServiceProvider();
        VetoableDesignTime.Override.Value = false;
        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(sp));
            Assert.Contains("database provider", ex.Message);
        }
        finally { VetoableDesignTime.Override.Value = null; }
    }

    [Fact]
    public async Task A_model_Vetoable_refuses_stops_the_start_not_the_first_request()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var s = new ServiceCollection();
        s.AddDbContext<ShopDb>(o => o.UseSqlite(connection));
        s.AddVetoable<ShopDb>(v => v.UseJson("""{ "entities": { "Invoices": {} } }"""));
        await using var sp = s.BuildServiceProvider();
        VetoableDesignTime.Override.Value = false;
        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(sp));
            Assert.Contains("vetoable.json names entity 'Invoices'", ex.Message);
        }
        finally { VetoableDesignTime.Override.Value = null; }
    }
}
