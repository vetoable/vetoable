using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0025: one upgrade step is written once and said in each provider's own SQL. These tests run on SQLite only, so for PostgreSQL
/// and SQL Server they hold the text of each step: the column types those servers know, their JSON functions, and SQL Server's
/// deferred batches. Names are quoted here the standard way ("schema"."table"); a real SQL Server context writes [schema].[table].
/// </summary>
public class UpgradeSqlByProviderTests
{
    private static SqlDialect Dialect(Shop shop, SqlKind kind) =>
        new(kind, new RelationalSqlGenerationHelper(new RelationalSqlGenerationHelperDependencies()), shop.Query(db => db.Model));

    [Fact]
    public async Task A_package_step_is_given_each_providers_own_words()
    {
        await using var shop = new Shop();
        string Words(SqlKind kind)
        {
            var sql = new PackageSql(Dialect(shop, kind));
            return $"{sql.Provider}: {sql.AddColumn} | {sql.Text(50)} | {sql.Int} | {sql.Guid}";
        }
        Assert.Equal("Sqlite: ADD COLUMN | TEXT | INTEGER | TEXT", Words(SqlKind.Sqlite));
        Assert.Equal("Postgres: ADD COLUMN | character varying(50) | integer | uuid", Words(SqlKind.Postgres));
        Assert.Equal("SqlServer: ADD | nvarchar(50) | int | uniqueidentifier", Words(SqlKind.SqlServer));
        // The step a package writes with them, as its author would: one line that fits every provider.
        var package = new FakePackage(2);
        await using var withPackage = new Shop(extra: s => s.AddVetoablePackage(package));
        Assert.Equal(["""ALTER TABLE "vetoable"."fake_Notes" ADD "Tag" nvarchar(50) NULL"""], package.Steps[0].Statements(new PackageSql(Dialect(withPackage, SqlKind.SqlServer))));
        Assert.Equal(["""ALTER TABLE "vetoable"."fake_Notes" ADD COLUMN "Tag" character varying(50) NULL"""], package.Steps[0].Statements(new PackageSql(Dialect(withPackage, SqlKind.Postgres))));
    }

    [Fact]
    public async Task The_steps_for_PostgreSQL_are_written_in_its_own_types_and_JSON_functions()
    {
        await using var shop = new Shop();
        var d = Dialect(shop, SqlKind.Postgres);
        Assert.Equal(
        [
            """ALTER TABLE "vetoable"."ChangeSets" ADD COLUMN "AgentId" character varying(256) NULL""",
            """ALTER TABLE "vetoable"."ChangeSets" ADD COLUMN "ActionName" character varying(256) NOT NULL DEFAULT ''""",
            """UPDATE "vetoable"."ChangeSets" SET "ActionName" = COALESCE(jsonb_extract_path_text("Json"::jsonb, 'Action', 'ActionName'), ''), "AgentId" = COALESCE(jsonb_extract_path_text("Json"::jsonb, 'Author', 'Actor', 'Id'), CASE WHEN jsonb_extract_path_text("Json"::jsonb, 'Author', 'Kind') = 'Agent' THEN jsonb_extract_path_text("Json"::jsonb, 'Author', 'Id') END)""",
            """CREATE INDEX "IX_ChangeSets_ActionName_CreatedAtTicks" ON "vetoable"."ChangeSets" ("ActionName", "CreatedAtTicks")""",
            """CREATE INDEX "IX_ChangeSets_AgentId_CreatedAtTicks" ON "vetoable"."ChangeSets" ("AgentId", "CreatedAtTicks")""",
        ], UpgradeSteps.From(4)!.Statements(d));
        Assert.Equal(
        [
            """ALTER TABLE "vetoable"."ChangeSets" ADD COLUMN "IsTrial" boolean NOT NULL DEFAULT false""",
            """CREATE TABLE "vetoable"."Packages" ("Id" character varying(32) NOT NULL, "Version" integer NOT NULL, CONSTRAINT "PK_Packages" PRIMARY KEY ("Id"))""",
        ], UpgradeSteps.From(5)!.Statements(d));
        Assert.Equal(
        [
            """ALTER TABLE "vetoable"."Audit" ADD COLUMN "HashVersion" integer NOT NULL DEFAULT 1""",
            """CREATE TABLE "vetoable"."AuditHeads" ("ChainId" uuid NOT NULL, "Entries" bigint NOT NULL, "LastSeq" bigint NOT NULL, CONSTRAINT "PK_AuditHeads" PRIMARY KEY ("ChainId"))""",
            """
            INSERT INTO "vetoable"."AuditHeads" ("ChainId", "Entries", "LastSeq") SELECT "ChangeSetId", COUNT(*), MAX("Seq") FROM "vetoable"."Audit" GROUP BY "ChangeSetId"
            """,
            """CREATE INDEX "IX_AuditHeads_LastSeq" ON "vetoable"."AuditHeads" ("LastSeq")""",
        ], UpgradeSteps.From(6)!.Statements(d));
        Assert.Equal(
        [
            """CREATE TABLE "vetoable"."ChangeSetInstructions" ("ChangeSetId" uuid NOT NULL, "Source" character varying(64) NOT NULL, "InstructionId" character varying(256) NOT NULL, "Version" integer NOT NULL, CONSTRAINT "PK_ChangeSetInstructions" PRIMARY KEY ("ChangeSetId", "Source", "InstructionId", "Version"))""",
            """INSERT INTO "vetoable"."ChangeSetInstructions" ("ChangeSetId", "Source", "InstructionId", "Version") SELECT DISTINCT c."Id", lower(e->>'Source'), lower(e->>'Id'), (e->>'Version')::integer FROM "vetoable"."ChangeSets" c CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(c."Json"::jsonb -> 'Origin' -> 'Instructions') = 'array' THEN c."Json"::jsonb -> 'Origin' -> 'Instructions' ELSE '[]'::jsonb END) e WHERE length(e->>'Source') BETWEEN 1 AND 64 AND length(e->>'Id') BETWEEN 1 AND 256 AND e->>'Source' ~ '^[A-Za-z0-9._:-]+$' AND e->>'Id' ~ '^[A-Za-z0-9._:-]+$'""",
            """CREATE INDEX "IX_ChangeSetInstructions_Source_InstructionId" ON "vetoable"."ChangeSetInstructions" ("Source", "InstructionId")""",
        ], UpgradeSteps.From(7)!.Statements(d));
        // What runs at every start for rows an older instance wrote: the same fill, only for rows still empty.
        Assert.Equal(
        [
            """UPDATE "vetoable"."ChangeSets" SET "ActionName" = COALESCE(jsonb_extract_path_text("Json"::jsonb, 'Action', 'ActionName'), ''), "AgentId" = COALESCE(jsonb_extract_path_text("Json"::jsonb, 'Author', 'Actor', 'Id'), CASE WHEN jsonb_extract_path_text("Json"::jsonb, 'Author', 'Kind') = 'Agent' THEN jsonb_extract_path_text("Json"::jsonb, 'Author', 'Id') END) WHERE "ActionName" = ''""",
        ], UpgradeSteps.Heal(d));
    }

    [Fact]
    public async Task The_steps_for_SQL_Server_are_written_in_its_own_types_and_JSON_functions()
    {
        await using var shop = new Shop();
        var d = Dialect(shop, SqlKind.SqlServer);
        Assert.Equal(
        [
            """ALTER TABLE "vetoable"."ChangeSets" ADD "AgentId" nvarchar(256) NULL""",
            """ALTER TABLE "vetoable"."ChangeSets" ADD "ActionName" nvarchar(256) NOT NULL DEFAULT N''""",
            """EXEC(N'UPDATE "vetoable"."ChangeSets" SET "ActionName" = COALESCE(JSON_VALUE("Json", ''$.Action.ActionName''), N''''), "AgentId" = COALESCE(JSON_VALUE("Json", ''$.Author.Actor.Id''), CASE WHEN JSON_VALUE("Json", ''$.Author.Kind'') = ''Agent'' THEN JSON_VALUE("Json", ''$.Author.Id'') END)')""",
            """CREATE INDEX "IX_ChangeSets_ActionName_CreatedAtTicks" ON "vetoable"."ChangeSets" ("ActionName", "CreatedAtTicks")""",
            """CREATE INDEX "IX_ChangeSets_AgentId_CreatedAtTicks" ON "vetoable"."ChangeSets" ("AgentId", "CreatedAtTicks")""",
        ], UpgradeSteps.From(4)!.Statements(d));
        Assert.Equal(
        [
            """ALTER TABLE "vetoable"."ChangeSets" ADD "IsTrial" bit NOT NULL DEFAULT 0""",
            """CREATE TABLE "vetoable"."Packages" ("Id" nvarchar(32) NOT NULL, "Version" int NOT NULL, CONSTRAINT "PK_Packages" PRIMARY KEY ("Id"))""",
        ], UpgradeSteps.From(5)!.Statements(d));
        Assert.Equal(
        [
            """ALTER TABLE "vetoable"."Audit" ADD "HashVersion" int NOT NULL DEFAULT 1""",
            """CREATE TABLE "vetoable"."AuditHeads" ("ChainId" uniqueidentifier NOT NULL, "Entries" bigint NOT NULL, "LastSeq" bigint NOT NULL, CONSTRAINT "PK_AuditHeads" PRIMARY KEY ("ChainId"))""",
            """
            INSERT INTO "vetoable"."AuditHeads" ("ChainId", "Entries", "LastSeq") SELECT "ChangeSetId", COUNT(*), MAX("Seq") FROM "vetoable"."Audit" GROUP BY "ChangeSetId"
            """,
            """CREATE INDEX "IX_AuditHeads_LastSeq" ON "vetoable"."AuditHeads" ("LastSeq")""",
        ], UpgradeSteps.From(6)!.Statements(d));
        Assert.Equal(
        [
            """CREATE TABLE "vetoable"."ChangeSetInstructions" ("ChangeSetId" uniqueidentifier NOT NULL, "Source" nvarchar(64) NOT NULL, "InstructionId" nvarchar(256) NOT NULL, "Version" int NOT NULL, CONSTRAINT "PK_ChangeSetInstructions" PRIMARY KEY ("ChangeSetId", "Source", "InstructionId", "Version"))""",
            """EXEC(N'INSERT INTO "vetoable"."ChangeSetInstructions" ("ChangeSetId", "Source", "InstructionId", "Version") SELECT DISTINCT c."Id", lower(e.Source), lower(e.Id), e.Version FROM "vetoable"."ChangeSets" c CROSS APPLY OPENJSON(c."Json", ''$.Origin.Instructions'') WITH (Source nvarchar(300) ''$.Source'', Id nvarchar(300) ''$.Id'', Version int ''$.Version'') e WHERE len(e.Source) BETWEEN 1 AND 64 AND len(e.Id) BETWEEN 1 AND 256 AND e.Source COLLATE Latin1_General_BIN NOT LIKE ''%[^A-Za-z0-9._:-]%'' AND e.Id COLLATE Latin1_General_BIN NOT LIKE ''%[^A-Za-z0-9._:-]%''')""",
            """CREATE INDEX "IX_ChangeSetInstructions_Source_InstructionId" ON "vetoable"."ChangeSetInstructions" ("Source", "InstructionId")""",
        ], UpgradeSteps.From(7)!.Statements(d));
        // What runs at every start for rows an older instance wrote: the same fill, only for rows still empty.
        Assert.Equal(
        [
            """EXEC(N'UPDATE "vetoable"."ChangeSets" SET "ActionName" = COALESCE(JSON_VALUE("Json", ''$.Action.ActionName''), N''''), "AgentId" = COALESCE(JSON_VALUE("Json", ''$.Author.Actor.Id''), CASE WHEN JSON_VALUE("Json", ''$.Author.Kind'') = ''Agent'' THEN JSON_VALUE("Json", ''$.Author.Id'') END) WHERE "ActionName" = N''''')""",
        ], UpgradeSteps.Heal(d));
    }

    [Fact]
    public async Task A_packages_part_of_the_script_checks_its_stamp_in_the_servers_own_way_before_it_moves_it()
    {
        await using var shop = new Shop();
        var package = new FakePackage(2);
        var step = package.Steps[0];
        var read = """SELECT "Version" FROM "vetoable"."Packages" WHERE "Id" = 'fake'""";
        var exists = """SELECT 1 FROM "vetoable"."Packages" WHERE "Id" = 'fake'""";

        var postgres = Dialect(shop, SqlKind.Postgres);
        Assert.Equal($"DO $$ BEGIN IF ({read}) IS DISTINCT FROM 1 THEN RAISE EXCEPTION 'Package fake is not at schema version 1: nothing was changed.'; END IF; END $$;\n", PackageTables.GuardSql(postgres, package, step));
        Assert.Equal($"DO $$ BEGIN IF EXISTS ({exists}) THEN RAISE EXCEPTION 'Package fake already has its tables: nothing was changed.'; END IF; END $$;\n", PackageTables.AbsentGuardSql(postgres, package));

        var sqlServer = Dialect(shop, SqlKind.SqlServer);
        Assert.Equal($"IF ({read}) <> 1 THROW 50000, 'Package fake is not at schema version 1: nothing was changed.', 1;\n", PackageTables.GuardSql(sqlServer, package, step));
        Assert.Equal($"IF EXISTS ({exists}) THROW 50000, 'Package fake already has its tables: nothing was changed.', 1;\n", PackageTables.AbsentGuardSql(sqlServer, package));

        // SQLite has no statement that can stop a script: the check is a comment for the person who runs it.
        var sqlite = Dialect(shop, SqlKind.Sqlite);
        Assert.Equal($"-- Check first: {read}; must say 1.\n", PackageTables.GuardSql(sqlite, package, step));
        Assert.Equal($"-- Check first: {exists}; must return no row.\n", PackageTables.AbsentGuardSql(sqlite, package));

        // The stamp moves only from the version the step starts at, on every provider.
        Assert.All([postgres, sqlServer, sqlite], d =>
            Assert.Equal("""UPDATE "vetoable"."Packages" SET "Version" = 2 WHERE "Id" = 'fake' AND "Version" = 1""", PackageTables.StampSql(d, package, step)));
    }
}
