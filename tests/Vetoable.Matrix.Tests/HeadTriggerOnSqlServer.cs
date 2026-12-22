using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>SQL Server only (no SQLite copy): a host's trigger on the head table adds its rows to what ExecuteNonQuery returns; the store's count must not.</summary>
[Collection("db")]
public class HeadTriggerOnSqlServer(Databases dbs)
{
    [Fact]
    public async Task A_host_trigger_on_the_head_table_does_not_inflate_the_stores_own_row_count_of_an_action_that_appends_an_audit_entry()
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(Provider.SqlServer), extra: s => s.AddVetoablePackage(new FakePackage(1)), configureVetoable: v => v.AddPackageActions<FakeActions>("fake"));
        shop.Auth.Rights.Add("lessons.manage");
        await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default); // the tables
        shop.Query(db => db.Database.ExecuteSqlRaw("CREATE TABLE dbo.HeadLog (Id int IDENTITY PRIMARY KEY, At datetime2 NOT NULL DEFAULT SYSUTCDATETIME())"));
        shop.Query(db => db.Database.ExecuteSqlRaw("CREATE TRIGGER vetoable.HeadsLogged ON vetoable.AuditHeads AFTER INSERT, UPDATE AS INSERT INTO dbo.HeadLog DEFAULT VALUES"));
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.audited", new { id = 71 }), Principal.Human("jordan"), InitiatorKind.Human);
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"));
        Assert.True(done.Status == ChangeSetStatus.Applied, done.StatusReason);
        Assert.True(shop.Query(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM dbo.HeadLog").Single()) > 0); // the trigger did fire
        var counted = FakeActions.Counted[71];
        Assert.Equal(2, counted["AuditHeads"]); // the count-up and the end: the store's two statements, one row each, not the trigger's rows
        Assert.Equal(2, counted["Audit"]);
    }
}
