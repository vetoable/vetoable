// The SQLite cases of tests/Vetoable.Matrix.Tests/BoundaryOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>ADR 0004 §3, matrix A4, A5, A7, A18, A21, A25: nothing writes past the run, on every provider.</summary>
[Collection("sqlite-db")]
public class BoundaryOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");

    private Shop Shop(Provider p)
    {
        var use = dbs.Fresh(p);
        return new Shop(useDatabase: use, extra: s => s.AddSingleton(Databases.OtherConnection(use)));
    }

    private static async Task AssertRefusedAndNothingWritten(Shop shop, string action)
    {
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call(action, new { }), Jordan, InitiatorKind.Human));
        Assert.All(shop.Query(db => db.Orders.ToList()), o => Assert.Equal("Delivered", o.Status));
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));
        Assert.Equal(0, shop.Query(db => db.Set<OutboxRow>().Count(o => o.Kind != OutboxRow.EventKind)));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Second_context_is_refused_A4(Provider p)
    {
        await using var shop = Shop(p);
        await AssertRefusedAndNothingWritten(shop, "guard.second_context");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))] // SQLite: caught by the fact check
    public async Task Raw_command_on_the_runs_own_connection_is_refused_before_it_runs_A5a(Provider p)
    {
        await using var shop = Shop(p);
        await AssertRefusedAndNothingWritten(shop, "guard.raw_own_connection");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Raw_command_on_another_connection_is_refused_A5b_A6(Provider p)
    {
        await using var shop = Shop(p);
        await AssertRefusedAndNothingWritten(shop, "guard.raw_other_connection");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Actions_cannot_write_vetoable_tables_A7(Provider p)
    {
        await using var shop = Shop(p);
        await AssertRefusedAndNothingWritten(shop, "guard.vetoable_table");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Writes_after_the_run_are_refused_A18(Provider p)
    {
        await using var shop = Shop(p);
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("guard.write_on_dispose", new { }), Jordan, InitiatorKind.Human));
        Assert.Contains("after the change was finished", ex.ToString());
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1049).Status)); // not autocommitted after rollback
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Caught_database_failure_fails_the_run_A21(Provider p)
    {
        await using var shop = Shop(p);
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("guard.catch_failure", new { }), Jordan, InitiatorKind.Human));
        Assert.Contains("must not catch database failures", ex.Message);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Nested_run_is_refused_A25(Provider p)
    {
        await using var shop = Shop(p);
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("guard.nested", new { }), Jordan, InitiatorKind.Human));
        Assert.Contains("cannot propose or apply another change", ex.Message); // the first line, not only the context guard behind it
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));
    }
}
