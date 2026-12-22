# ADR 0025: Vetoable upgrades its own tables

Status: accepted (2026-12-18) as the owner's decision: the upgrade path ships before publication, and it is a release gate for v0.1. Spec first: this ADR, then the code. It replaces the "Vetoable never alters existing tables" rule of [ADR 0011](0011-one-line.md) §2 and [ADR 0015](0015-http-api-contract.md); the first step (4 to 5) is the change [ADR 0024](0024-the-agent-learns-from-reviews.md) made to the change-set row.

## Context

A database whose stamp (`vetoable.Schema`) is older than the library's version stops the app at startup, and the message says to drop Vetoable's tables. Those tables hold the hash-chained audit log and the pending suggestions. That was acceptable while no release existed. After v0.1 it is not: the next bumps are near (a `Lessons` table and a trial mark, ADR 0024), and a team that approved suggestions last week must not lose them, or the proof of who approved what, because it updated a package.

## Decision

### 1. Steps

An upgrade is a list of **ordered steps, one per schema version**: step N moves a database from N to N+1. A step may only **add**:

- `CREATE TABLE`;
- `ADD COLUMN`, nullable or with a default;
- `CREATE INDEX`;
- a **data fill** for the new columns, computed from data already stored.

A step never changes or removes a column, a row's meaning, or a table, and **never rewrites a field that the audit hash covers** (the audit row's event, actor, time, payload and hashes, and the change set's stored JSON). So the audit chain verifies after every step exactly as before; a test checks it.

A **destructive change** (drop, rename, retype, rewrite of hashed data) is never a step and never automatic. It would need its own ADR, a documented export first, and an explicit action by a person. Nothing in Vetoable's messages tells anyone to drop the audit tables.

The steps live in one list in code (`UpgradeSteps`). A test fails when the list has a gap, when it does not end at the current version, or when a step has no frozen test snapshot (§9).

### 2. One step, one transaction, the stamp first

Each step runs in **one transaction** together with its stamp update:

1. the transaction begins;
2. `UPDATE Schema SET Version = N+1 WHERE Id = 1 AND Version = N` (the **compare-and-set**; §3);
3. the step's statements;
4. the transaction ends, and the stamp and the step take effect together.

| Provider | DDL in a transaction | What a crash in the middle leaves |
|---|---|---|
| PostgreSQL | yes | nothing: the database still says N and has none of the step |
| SQL Server | yes (`ALTER TABLE ADD`, `CREATE INDEX` and `UPDATE` are all transactional) | nothing |
| SQLite | yes | nothing: the journal rolls the file back |

So there is no half-finished step to repair: after a crash the stamp still says N, and the next start runs the whole step again. A provider that could not run DDL in a transaction would need idempotent statements (`IF NOT EXISTS`) and the stamp written last; none of the three needs it, and a new provider must say so in its own ADR.

### 3. Two instances starting at once

The stamp update in step 2 is the lock. The first instance changes the row and holds its row lock (SQLite: the database's write lock) until it commits. The second instance's update waits for the first, then finds `Version = N+1`, changes **zero rows**, rolls back, reads the stamp again, and carries on: no error, no second run. This is a compare-and-set on the stamp, so it needs no advisory lock, no `sp_getapplock` and no extra table, and it works the same on the three providers. The waiting instance is bounded by the command timeout; the upgrade sets it to ten minutes for all its own commands (the stamp read included, which also waits on the lock) and restores it.

A larger table makes the first step longer, never wrong: a step is a single update over the table, which is fine for the audit-log sizes this library targets. A future step on a huge table must say how it keeps the transaction short.

### 4. Which databases are upgraded, which are refused

| Stamp found | What happens |
|---|---|
| the current version | starts |
| 4 up to current minus 1, `UpgradeTables` on | the steps run in order, then it starts |
| 4 up to current minus 1, `UpgradeTables` off | stops: says what is pending and names the script (§6) |
| **newer** than the library | stops with a plain message; this version **never writes** to a newer schema and does not start on it |
| older than 4, or none | stops with a plain message; nothing is changed |

**Preview schemas older than 4 never shipped.** They were written only by pre-release builds; no release can read them. Vetoable does not carry steps for them: the stop-with-message stays, with new words. The message says the tables come from a pre-release build, that Vetoable changed nothing, and gives two ways on that lose nothing: use a database that has no Vetoable tables yet, or keep this one for the build that wrote it; if the log must be kept, export it first (§7). It does not mention dropping anything.

### 5. When the upgrade runs

**At startup, by default**, in the schema check that already runs before the app takes requests, and on first use if the tables were not there at startup. `VetoableOptions.UpgradeTables` (default `true`) switches it off for teams whose DDL goes through a DBA or a pipeline; then an older stamp stops the app with the message of §4. The upgrade is also noted in the startup log ("Vetoable upgraded its tables from schema version 4 to 5").

A team that runs an upgrade at startup must stop older instances first: an instance of the old version that is still running writes rows without the new columns' values. They stay at their defaults (`ActionName` empty, `AgentId` null) and are **not counted in the review record** until the next start of the new version, which fills them again: once the tables are current, every start runs the fill with `WHERE ActionName = ''`, which seeks the `ActionName` index and reads only the rows it fills (only while `UpgradeTables` is on). A rolling deploy is therefore a written limit, not a promise.

### 6. The script for a DBA

`VetoableUpgrade.ScriptAsync(DbContext)` returns the SQL of the pending steps for the connected provider: one transaction, a check that the stamp is still N, the stamp update, the statements. It never changes the database. Running the script by hand and then starting the app is the same as letting the app do it, because the stamp is part of the script.

**`vetoable upgrade --script [--project <dir>] [--output <file>]` is the way to get it.** In this mode Vetoable itself changes nothing: the script service is the first of its hosted services and writes the file, no upgrade step runs, no table is created (any first use of the tables is refused with a plain message), and the sweeper and the dispatcher do not run. The app's **own** startup code (its migrations, its hosted services, its seeding) still runs, exactly as with `init`: run the command where that is safe. The CLI is the natural place: it is the tool a person already runs once, outside the app, for `init`; it starts the app the same way (an environment variable names the output file), writes the script and stops the app, so the script is made for the app's own provider and connection settings without a second place to configure them. Unlike `init`, it works in any environment, because Vetoable's part only reads. The library function is the same code, for hosts that print the script from their own pipeline.

### 7. Export before anything is lost

The audit log can be exported as JSON lines (`GET /vetoable/audit/export`, an auditor's right) while the app runs. While it cannot start, the database's own tools are the export: `pg_dump --schema=vetoable`, `bcp` or a scripted `SELECT` on SQL Server, `sqlite3 .dump`. [Limits](../limits.md) says this once; every message that touches a refused database points to it.

### 8. The first step, 4 to 5

Adds `ChangeSets.AgentId` (nullable, 256) and `ChangeSets.ActionName` (not null, default empty, 256), the indexes on `(ActionName, CreatedAtTicks)` and `(AgentId, CreatedAtTicks)`, and fills both from each row's stored JSON with the provider's JSON functions (`json_extract`, `jsonb_extract_path_text`, `JSON_VALUE`), in the same statement for every row, before the indexes are built:

- `ActionName` = `Action.ActionName`;
- `AgentId` = `Author.Actor.Id` when a person acted through an agent, else `Author.Id` when the author is an agent, else null (what `SuggestionCounts.AgentOf` returns).

The stored JSON, the version column and the audit rows are not touched. An `AgentId` or `ActionName` longer than 256 characters (the columns' length) fails the step, and with it the whole upgrade: the transaction ends with nothing changed, and the message names the database's own error. Action names and agent ids are short identifiers, so none is expected.

### 9. How a step is tested

Per provider (SQLite here, PostgreSQL and SQL Server in the matrix):

- the old schema is built from a **frozen model snapshot** of that version, checked into the tests, never from the current model; its rows come from a real run of the current library (applied, rejected, pending, an agent's and a person's own suggestions, audit entries, a question) and are written into the frozen tables;
- the current library starts on it and the test asserts: the stamp, the filled columns, the indexes, the audit chain, a pending suggestion approved and applied, and the review-record counts equal to those before;
- two concurrent starts run one upgrade and fail with nothing; a crash injected after the statements and before the transaction ends leaves the old schema and the next start completes; a newer stamp and a switched-off upgrade each stop with their message.

**The next bump** adds a frozen snapshot of the version it leaves (the version that was current before the bump, one class), one step, and one entry in the list of cases: "a database stamped N-1 upgrades". A guard test fails if a step has no snapshot.

## Consequences

- Updating the package no longer costs the audit log. The release notes carry one line, "upgrade tested from version N-1" ([publish checklist](../release/publish-checklist.md)).
- The rule "additive only" is a promise: a change the rule cannot express waits for an ADR and an export, not a step.
- The in-memory store has no tables: its upgrade is a no-op.
- Written limits: older instances must be stopped first (§5); a step on a very large table holds its transaction for the whole fill (§3); the pre-release schemas (§4) have no path.
