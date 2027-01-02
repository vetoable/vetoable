using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>
/// SQL Server only (no SQLite copy). ADR 0034 §4: "false, and nothing written". A host's trigger on the suggestions' table that
/// has no SET NOCOUNT ON adds its rows to what ExecuteNonQuery returns, so a writer that trusted that number would take its own
/// successful update for a lost race: it would answer false with the row already changed and no audit entry beside it.
/// </summary>
[Collection("db")]
public class WriterTriggerOnSqlServer(Databases dbs)
{
    [Fact]
    public async Task A_host_trigger_on_the_suggestions_table_does_not_turn_a_written_transition_into_a_lost_race()
    {
        var use = dbs.Fresh(Provider.SqlServer);
        await using var shop = new Shop(useDatabase: use);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        await store.ListAsync([ChangeSetStatus.Pending], 1, default); // the host creates the tables
        var connect = Databases.OtherConnection(use);
        var writes = EvidenceWriterOnEveryProvider.Writes();
        var writer = new EvidenceTableWriter(VetoableSqlDialect.SqlServer);

        async Task<bool> WriteAsync(EvidenceWriterOnEveryProvider.Write w)
        {
            await using var c = connect();
            await c.OpenAsync();
            await using var t = await c.BeginTransactionAsync();
            var ok = w.Expected is { } expected ? await writer.TryUpdateAsync(c, t, w.ChangeSet, expected, w.Audit, w.Events) : await Insert(c, t, w);
            await t.CommitAsync();
            return ok;
        }
        async Task<bool> Insert(DbConnection c, DbTransaction t, EvidenceWriterOnEveryProvider.Write w) { await writer.InsertAsync(c, t, w.ChangeSet, w.Audit, w.Events); return true; }
        async Task<int> Scalar(string sql)
        {
            await using var c = connect();
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
        }

        await Scalar("CREATE TABLE dbo.SuggestionLog (Id int IDENTITY PRIMARY KEY, At datetime2 NOT NULL DEFAULT SYSUTCDATETIME()); SELECT 0");
        await Scalar("EXEC('CREATE TRIGGER vetoable.SuggestionsLogged ON vetoable.ChangeSets AFTER INSERT, UPDATE AS INSERT INTO dbo.SuggestionLog DEFAULT VALUES'); SELECT 0");

        Assert.True(await WriteAsync(writes[0]));
        Assert.True(await WriteAsync(writes[2]), "The transition was written, and the writer answered that it lost a race.");
        Assert.True(await WriteAsync(writes[4]));
        Assert.False(await WriteAsync(writes[2])); // a real lost race is still one: from version 1 again
        Assert.Equal(3, await Scalar("SELECT COUNT(*) FROM dbo.SuggestionLog"));                                             // the trigger fired for each write
        Assert.Equal(3, await Scalar($"SELECT COUNT(*) FROM vetoable.Audit WHERE ChangeSetId = '{writes[0].ChangeSet.Id}'")); // and each has its entry

        var read = await store.GetAsync(writes[0].ChangeSet.Id, default);
        Assert.Equal((3, ChangeSetStatus.Applied), (read!.Version, read.Status));
        var verify = await AuditVerifier.VerifyAsync(store, read, default);
        Assert.True(verify.Intact, string.Join("\n", verify.Problems.Select(x => x.Text)));
    }
}
