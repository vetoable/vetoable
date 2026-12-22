using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>ADR 0025 §1: a step only adds - on every provider's SQL, with no database needed (nothing connects).</summary>
public class SchemaUpgradeStepsTests
{
    private static readonly Regex Allowed = new(@"^(ALTER TABLE \S+ ADD( COLUMN)? \S+ [\w() ]+( NOT)? NULL( DEFAULT (N?''|false|0|1))?|CREATE TABLE \S+ \(.+\)|CREATE (UNIQUE )?INDEX \S+ ON \S+ \(.+\)|(EXEC\(N')?UPDATE \S+ SET .+|(EXEC\(N')?INSERT INTO \S+ \(.+\) SELECT .+)$", RegexOptions.Singleline);
    private static readonly Regex Forbidden = new(@"(?i)\b(DROP|DELETE|RENAME|TRUNCATE|ALTER COLUMN|Audit|Hash|PrevHash|Payload\w*)\b");

    /// <summary>
    /// The one thing a step may do to the audit table: add a column of its own (ADR 0029: HashVersion, 1 for every entry there).
    /// Never a column the hash covers, never an UPDATE: the rows keep every byte they were hashed from.
    /// </summary>
    private static readonly Regex NewAuditColumn = new(@"^ALTER TABLE \S*[\[""]Audit[\]""] ADD( COLUMN)? [\[""](?<column>\w+)[\]""] \w+ NOT NULL DEFAULT 1$");
    private static readonly string[] Hashed = ["Seq", "ChangeSetId", "Event", "ActorId", "AtUtc", "AtTicks", "PayloadJson", "PrevHash", "Hash"];

    private static DbContext Context(Provider p) => new ShopDb(p switch
    {
        Provider.Postgres => new DbContextOptionsBuilder<ShopDb>().UseNpgsql("Host=nowhere;Database=x").Options,
        Provider.SqlServer => new DbContextOptionsBuilder<ShopDb>().UseSqlServer("Server=nowhere;Database=x").Options,
        _ => new DbContextOptionsBuilder<ShopDb>().UseSqlite("Data Source=nowhere.db").Options,
    });

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public void Every_step_only_adds_and_never_touches_what_the_audit_hash_covers(Provider p)
    {
        using var db = Context(p);
        var dialect = SqlDialect.For(db)!;
        foreach (var step in UpgradeSteps.All)
            foreach (var sql in step.Statements(dialect))
            {
                Assert.Matches(Allowed, sql);
                if (NewAuditColumn.Match(sql) is { Success: true } added)
                {
                    Assert.DoesNotContain(added.Groups["column"].Value, Hashed);
                    Assert.DoesNotMatch(@"(?i)\b(DROP|DELETE|RENAME|TRUNCATE|ALTER COLUMN|UPDATE)\b", sql);
                    continue;
                }
                if (sql.Contains("INSERT INTO", StringComparison.Ordinal) && sql.Contains("ChangeSetInstructions", StringComparison.Ordinal)) // the instruction index (ADR 0026 point 31), read from the stored JSON of the change sets
                {
                    Assert.Matches(@"^(EXEC\(N')?INSERT INTO \S*[\[""]ChangeSetInstructions[\]""] \([^)]+\) SELECT .+ FROM \S*[\[""]ChangeSets[\]""] c[ ,]", sql);
                    Assert.DoesNotMatch(@"(?i)\b(DROP|DELETE|RENAME|TRUNCATE|UPDATE|Audit\w*|Hash|PrevHash)\b", sql); // the audit table and its hashed fields are not read, let alone written
                    continue;
                }
                if (sql.StartsWith("INSERT", StringComparison.Ordinal)) // the heads, counted from the audit table: it is read, never written
                {
                    Assert.Matches(@"^INSERT INTO \S*[\[""]AuditHeads[\]""] \([^)]+\) SELECT [\[""]ChangeSetId[\]""], COUNT\(\*\), MAX\([\[""]Seq[\]""]\) FROM \S*[\[""]Audit[\]""] GROUP BY [\[""]ChangeSetId[\]""]$", sql);
                    continue;
                }
                Assert.DoesNotMatch(Forbidden, sql);
                if (sql.Contains("UPDATE")) // the data fill: only the columns this step added, on the change-set table, and never the stored JSON or the version
                {
                    var set = sql[(sql.IndexOf(" SET ", StringComparison.Ordinal) + 5)..];
                    Assert.Matches(@"^[\[""]ActionName[\]""] = COALESCE", set);
                    Assert.DoesNotContain("WHERE", sql);
                    Assert.DoesNotMatch(@"SET [^=]*[\[""](Json|Version|Status)[\]""] =", sql);
                }
            }
    }
}
