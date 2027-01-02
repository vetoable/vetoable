using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests.OnSqlite;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0034 §4: schema/vetoable-tables.sqlite.sql is the SQLite shape of Vetoable's tables at the current schema version, as the
/// host creates them, written down for adapters (and the netstandard2.0 writer's tests, which have no EF Core to create them). It
/// must stay what the host really creates: this test reads the shape back from a database the host just made.
/// To accept a change made on purpose: VETOABLE_UPDATE_SCHEMA_SQL=1 dotnet test tests/Vetoable.EntityFrameworkCore.Tests --filter EvidenceSchemaFileTests
/// </summary>
[Collection("sqlite-db")]
public class EvidenceSchemaFileTests(Databases dbs)
{
    private static readonly string[] Tables = ["Schema", "ChangeSets", "ChangeSetRecords", "ChangeSetInstructions", "Audit", "AuditHeads", "Outbox", "Packages", "Questions"];

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Vetoable.slnx not found above the test output.");
    }

    [Fact]
    public async Task The_sqlite_file_is_the_shape_the_host_creates()
    {
        var use = dbs.Fresh(Provider.Sqlite);
        await using var shop = new Shop(useDatabase: use);
        await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default);

        await using var c = (SqliteConnection)Databases.OtherConnection(use)();
        await c.OpenAsync();
        var text = new StringBuilder()
            .Append("-- Vetoable's tables on SQLite at schema version ").Append(VetoableSchemaRow.Current).Append(", as the host creates them (ADR 0034 §4).\n")
            .Append("-- Generated from a real database; EvidenceSchemaFileTests keeps it so. SQLite has no schemas: the tables have their bare names.\n");
        foreach (var table in Tables)
        {
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT sql FROM sqlite_master WHERE tbl_name = $t AND sql IS NOT NULL ORDER BY type DESC, name";
            cmd.Parameters.AddWithValue("$t", table);
            await using var r = await cmd.ExecuteReaderAsync();
            var any = false;
            while (await r.ReadAsync()) { text.Append('\n').Append(r.GetString(0).Replace("\r\n", "\n")).Append(";\n"); any = true; }
            Assert.True(any, $"The host created no table {table}.");
        }
        text.Append($"\nINSERT INTO \"Schema\" (\"Id\", \"Version\") VALUES (1, {VetoableSchemaRow.Current});\n");

        var file = Path.Combine(Repo(), "schema", "vetoable-tables.sqlite.sql");
        if (Environment.GetEnvironmentVariable("VETOABLE_UPDATE_SCHEMA_SQL") == "1")
        {
            Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")), "The file is updated on a developer's machine and committed; CI only compares.");
            await File.WriteAllTextAsync(file, text.ToString(), new UTF8Encoding(false));
            return;
        }
        Assert.Equal(await File.ReadAllTextAsync(file), text.ToString());
    }
}
