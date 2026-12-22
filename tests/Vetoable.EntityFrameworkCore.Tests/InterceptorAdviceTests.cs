using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0004 §6: a SaveChanges interceptor that stamps rows makes every change Stale. Startup names the interceptors it sees.</summary>
public class InterceptorAdviceTests
{
    private sealed class StampsRows : SaveChangesInterceptor;

    private static ServiceProvider App(SqliteConnection db, bool withInterceptor)
    {
        var s = new ServiceCollection();
        s.AddScoped<ISaveChangesInterceptor, StampsRows>();
        s.AddDbContext<ShopDb>((sp, o) =>
        {
            o.UseSqlite(db);
            if (withInterceptor) o.AddInterceptors(sp.GetServices<ISaveChangesInterceptor>());
        });
        s.AddScoped<OrderService>();
        s.AddVetoable<ShopDb>(v => v.AddActions<OrderService>());
        return s.BuildServiceProvider();
    }

    private static async Task<SqliteConnection> Db()
    {
        var c = new SqliteConnection("DataSource=:memory:");
        await c.OpenAsync();
        return c;
    }

    [Fact]
    public async Task A_registered_SaveChanges_interceptor_is_named_in_the_startup_advice_and_does_not_degrade_health()
    {
        await using var db = await Db();
        await using var app = App(db, withInterceptor: true);
        _ = app.GetRequiredService<SemanticModel>(); // what the startup check builds before the app takes requests
        var health = app.GetRequiredService<VetoableHealth>();
        var advice = Assert.Single(health.Advice);
        Assert.Contains("StampsRows", advice);
        Assert.Contains("[Stamped(StampKind.Time)]", advice); // the declaration (ADR 0028), then the recipe
        Assert.Contains("\"stamped\": \"time\"", advice);
        Assert.Contains("IVetoableValues.UtcNow()", advice);
        Assert.Contains("VetoableExecutionContext.ActingAs", advice);
        Assert.False(health.Degraded);
    }

    [Fact]
    public async Task Without_interceptors_there_is_no_advice()
    {
        await using var db = await Db();
        await using var app = App(db, withInterceptor: false);
        _ = app.GetRequiredService<SemanticModel>();
        Assert.Empty(app.GetRequiredService<VetoableHealth>().Advice);
    }
}
