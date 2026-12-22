# Shape matrix: what can change data or leak it, and what v0.1 promises

Every row is a way data can change during an action run, a way the EF model can lay data out, a way keys are made,
or a way information can reach an agent. Every row gets exactly one v0.1 decision, and every decision is a test
on SQLite, PostgreSQL and SQL Server (unless the row says otherwise).

Decisions:
- **S** supported: shown in the diff, fingerprinted, applied exactly as approved.
- **RS** refused at startup: Vetoable does not start, the message lists what to change.
- **RR** refused at run: the proposal fails with a message for people; nothing is written.
- **L** limit: not detected; written in the ADR and the docs, with the rule that avoids it.

The rule for v0.1: **never apply something the approver did not see.** Breadth comes later, one row at a time.

## A. Write paths during a run

| # | Path | v0.1 | How it is enforced |
|---|---|---|---|
| A1 | Tracked entities + `SaveChanges` of the run's DbContext | S | relational diff, captured at the first SaveChanges command |
| A1b | `SaveChanges` that sends a single command (one row) | S | same capture point; the review proved the batch event misses it |
| A2 | `ExecuteUpdate` / `ExecuteDelete` | RR | command allow-list, before execution |
| A3 | `ExecuteSql*`, `FromSql*`, `SqlQuery*` | RR | command allow-list, before execution |
| A4 | Another DbContext instance (same or other type) on the same async flow, open or not | RR | `CommandExecuting.Context` is not the run's context |
| A5a | Raw ADO.NET / Dapper on the run's own connection | RR | SqlClient/Npgsql: refused before it runs (per flow and per connection); SQLite: fact check (`total_changes`, schema version) and the commit hook (a raw COMMIT becomes a rollback) |
| A5b | Raw ADO.NET / Dapper on another connection (SqlClient, Npgsql) | RR | provider diagnostics, before execution; proven by the startup canary |
| A6 | Raw ADO.NET with Microsoft.Data.Sqlite | RR | own connection: as A5a; other connection: blocked by the run's write lock |
| A6b | SQLite raw write after the run is closed (fire-and-forget on another connection) | L | SQLite has no provider diagnostics; written limit (final review F5) |
| A6c | A write through a connection to another database (a job library that keeps its jobs in a store of its own, here a second SQLite database) | L | outside the run's transaction: the dry run's rollback does not remove it; written limit (docs/limits.md), pinned by `ExecutionModeTests`; enqueue jobs from an effect handler, or skip the write when `VetoableExecutionContext.Mode` is `DryRun` |
| A7 | Writes to Vetoable's own tables (ChangeSets, Audit, Outbox) by an action | RR | tracked Vetoable entities in an action run are refused |
| A8 | `SaveChangesInterceptor` that changes entities | S | captured after interceptors; fields it stamps on every save are declared `stamped` (ADR 0028) or taken from `IVetoableValues`, else apply is Stale |
| A9 | Command interceptor that rewrites SQL | L | documented: interceptors that rewrite SQL are not supported |
| A10 | Database triggers | RS unless declared with the tables they write | catalog at startup; PG/SQLite fact check |
| A10b | SQLite with a declared trigger | S with per-table counts (`sqlite3_update_hook`), else RS | |
| A11 | Database cascade delete / set null known to the model | S if dependents are in the diff, else RR | dependents read from the database, ignoring query filters, one query per foreign key and SaveChanges, for every delete (rows created in the run included); each must be deleted by the action or have its foreign key written to another value (final reviews 5-7, R6, F3-fake, F3-merge, F3-mod) |
| A12 | Sequence / identity numbers consumed in dry-run | L | numbers are not part of the guarantee; documented (gaps) |
| A13 | Side effects outside the database (HTTP, files, queues) | L in v0.1, RR in v0.2 | outbox is the supported path; dry-run HTTP guard planned |
| A14 | Bulk copy (`SqlBulkCopy`, Npgsql `COPY`, bulk-extension libraries) | RR on PostgreSQL (Npgsql traces COPY); L on SQL Server (`SqlBulkCopy` raises no event); RS when a known bulk library is loaded | provider guard; startup check |
| A14b | An action commits, rolls back, disposes or replaces the run's transaction through EF | RR | transaction events refused outside the runner (final review F1) |
| A14c | An action commits the raw `DbTransaction` (`GetDbTransaction().Commit()`) | detected after the action, run refused; rows it committed before are a written limit | post-action transaction check |
| A14d | DDL on SQLite's own connection | RR | `PRAGMA schema_version` before and after the action (final review F4) |
| A9b | An app's command or transaction interceptor that sends commands on its own connection from the run's flow | SQL Server: RR before it runs (the command's connection must be the run's). PostgreSQL: the EF command whose slot it took is refused, so the run fails at that command; the interceptor's own write on its own connection is a written limit, and so is one made in `TransactionRollingBack` after the last EF command (dry-run then stays Pending, final review 3, T3) | final reviews F2c, K3, K4, T3 |
| A9c | An app's transaction interceptor that writes on the run's own connection (savepoint, commit) | SQL Server: RR (while EF does transaction work only `SAVE TRANSACTION x` / `ROLLBACK TRANSACTION x` pass as whole statements, what EF itself sends; `COMMIT`, `BEGIN TRAN` and batches are refused). PostgreSQL and SQLite: L (written limit; the write joins the run's transaction unseen; v0.2: a fact check after commit hooks). SQL Server, written limit (D1): an interceptor that sends EF's own `ROLLBACK TRANSACTION [savepoint]` during apply can undo part of what was shown; nothing beyond what was shown is written. | final reviews 3-6, T2, T2c, T2d, D1 |
| A9d | Npgsql tracing filtered by the app (`ConfigureTracing` filter that drops commands) | L: the guard sees only traced commands; documented: do not filter Vetoable's runs out of Npgsql tracing | final review 3, T1 |
| A15 | Insert/update/delete through stored procedures | RS unless declared like a trigger | model check at startup |
| A16 | Functions with writes called from LINQ (PG `VOLATILE`) | RR by the PostgreSQL fact check; startup refusal is v0.2 | PG fact check |
| A17 | FK actions in the database the model does not know; tables outside the model referencing it | RS | catalog at startup |
| A18 | Writes after the run's window (scope dispose, fire-and-forget) | RR | closed run object refuses every command |
| A19 | Work handed off the async flow (SuppressFlow, background queues, timers) | L | written next to A13 |
| A20 | PG rules, `INSTEAD OF` triggers on views | as A10 | catalog at startup |
| A21 | A failed SaveChanges that the action catches | RR | any failed SaveChanges fails the run |
| A22 | A concurrent write between read and write at apply | S | apply isolation; serialization failure is transient |
| A23 | Execution strategy / `EnableRetryOnFailure` | S | the whole run inside the strategy, state reset per attempt |
| A30 | Two applies of one suggestion at once (the approving request and the sweeper, two requests, two instances of the app) | S: one runner runs the action's method; one that comes late runs nothing and gets the first one's result | a claim on the suggestion's row, written before the method runs ([ADR 0032](../adr/0032-one-apply-runner.md)); `OneApplyRunnerOnEveryProvider` |
| A31 | Something the action does directly at apply (a file, a job store of its own), after an attempt that did not finish | L: it happens again when the method is run again - a retried attempt, a cancelled request, a crash, a method slower than `ApplyLease`. The rows are applied once. The outbox avoids it | written in the limits and the side effects recipe; the same tests pin when it repeats |
| A24 | An action that needs two context types | RR in v0.1, S in v0.2 | as A4 |
| A29 | App code that reads the current user directly during auto-apply | L until the `ICurrentUser` bridge (v0.2) | |
| A25 | Nested run (an action calls propose or apply) | RR | run object |
| A27 | An action reads a row outside the subject's scope by an id it was given | L for reads inside app code; RR for declared `[RefersTo]` arguments |
| A28 | Unknown commit outcome (connection lost during commit) | S: retries re-read the ChangeSet; Applied wins |
| A26 | Distributed cache, data protection or sessions stored in SQL inside an action | RR | as A5b (false refusal for cache reads: written) |

## B. Model shapes

| # | Shape | v0.1 |
|---|---|---|
| B1 | Scalar columns of the closed type set (text, numbers, bool, Guid, date/time, `byte[]`, enums) | S |
| B2 | Value converter to a closed-set type | S (provider value) |
| B3 | Value converter that can return null | S |
| B4 | Primitive collections | S |
| B5 | Complex type, single level | S |
| B6 | Complex type nested, complex collections, JSON-mapped complex/owned types | RR: startup continues and says so; an action that writes one is refused in the run (ADR 0027 §5); shown as paths in v0.2 |
| B7 | Owned types, same table (table splitting) | S: fields of the owner by path (`ShipToAddress.Street`), masked and taken back like any field (ADR 0027) |
| B8 | `OwnsMany` | RR as B6 (a generated shadow key next to the owner's: C5); v0.2 |
| B9 | Inheritance TPH | S; row scope declared on the root (it may test the type) applies to derived rows in writes, reads and approvals; a scope on a derived type is RS at startup |
| B10 | Inheritance TPT / TPC | S if the relational diff covers every table, else RS; TPC: a row is counted only in its own tables for the fact check (final review 7) |
| B11 | Many-to-many, implicit join entity | S (join rows are rows) |
| B12 | Many-to-many, explicit join entity | S |
| B13 | Keyless entities, views, functions | not changeable: S for reads, RR for writes |
| B14 | Global query filters | S (cascade counts ignore filters) |
| B15 | Shadow properties | S in the diff; never shown to agents |
| B16 | Concurrency tokens / rowversion | S; excluded from the fingerprint when database-generated; a token the app sets is declared `stamped: token` (ADR 0028) |
| B17 | Computed columns, database defaults on non-key columns | S as "generated" values (placeholders) |
| B18 | Temporal tables | L (history rows not shown) |
| B19 | Table splitting between unrelated types | S (rows joined by table and key) |
| B20 | Entity splitting (`SplitToTable`) | S (a row per table) |
| B21 | `OwnsOne(...).ToTable(...)` | S as B7 (one row per owner, key = the owner's) |
| B22 | Provider types outside the set: spatial, `hierarchyid`, ranges, PG enums, `JsonDocument` | RS by the closed type set at startup (not tested per type yet) |
| B23 | Custom `ValueGenerator` on a non-key column | S as a value (shown, fingerprinted), never a placeholder |
| B24 | Store default when the CLR value is the sentinel | S, shown as "(set by the database)" and not compared (final review S2); an explicit value is compared after save |

## C. Keys and generated values

| # | Case | v0.1 |
|---|---|---|
| C1 | Identity / auto-increment key | S as `+n` |
| C2 | Client-generated Guid key | S as `+n` |
| C3 | Natural key | S as a value |
| C4 | Composite key, all parts natural | S |
| C5 | Composite key with both generated and non-generated parts (foreign-key parts such as a tenant included) | RS (v0.2) |
| C6 | HiLo / sequence-based key generation | S (a context-less command is allowed only when its whole text is one sequence read as EF writes it, for any valid quoted name; no backslash inside the literal, so `standard_conforming_strings=off` cannot hide a second statement; values are placeholders) |
| C7 | Key set by an interceptor | S (diff after interceptors) |
| C8 | FK to a new row: same save, after an intermediate save, inside a key, to a derived type | S as a typed reference |
| C9 | New row's id inside an effect payload | S with `IVetoableOutbox.Ref(row)` (before or after the save): approvers see `{{ref Entity +n}}`, the delivered effect carries the real key; a ref to a row the change does not save is refused; outside a run the row must be saved first (sprint 2, X10) |
| C10 | Order of `+n` numbering | L (false Stale only) |
| C11 | Polymorphic references without an FK, ids pasted into text | L in v0.1: a generated id pasted without `Ref` differs at apply on databases that do not reuse ids, so the ChangeSet is Stale (safe; the hint "use Ref" is in the docs, not in the status text); S in v0.2 via `RefersTo` |
| C12 | Case and whitespace in natural keys under case-insensitive collation | L: two objects for one row by case or trailing space show as two rows; with different values the run is refused or Stale, never applied unseen (tested on SQL Server); v0.2: compare keys by the database's collation |
| C13 | One object writes several rows (a reused stub), several objects one row (`Clear`), an object re-keyed after saving, a row deleted and inserted again | S: a row is its entity and real key; the key it was written with is kept for scope checks; delete + insert of one key is one Modified row (final review 4, R1-R3; seeded random flows) |

## D. Operations

| # | Operation | v0.1 |
|---|---|---|
| D1 | Add / modify / delete | S |
| D2 | Added and deleted in the same run | S (not in the diff) |
| D3 | Re-parent (FK change to an existing or a new row) | S |
| D4 | Delete with unloaded dependents | RR |
| D5 | Value the column stores differently (scale, precision, length, code page) | S normalised by column facets, RR if it does not fit |
| D5a | A `DateTime` of Kind Utc or Local (`DateTime.UtcNow`, `DateTime.Now`) in a column that keeps no kind (SQLite, SQL Server `datetime2`/`datetime`, PostgreSQL `timestamp without time zone`) | S: shown, fingerprinted and taken back as the database keeps it, the clock time without `Z` or an offset; where the column gives the kind back (PostgreSQL `timestamp with time zone`) it is shown with `Z`. A `DateTimeOffset` keeps its offset on SQLite and SQL Server. What PostgreSQL's driver does not write (Local to `timestamp with time zone`, Utc to `timestamp without time zone`, a `DateTimeOffset` with an offset) fails in the driver's own words, as without Vetoable (`DateTimeKindOnEveryProvider`) |
| D6 | `Update`/`Attach` of a detached entity, delete of a stub | S, before of every column read from the database when the column first appears in the change, deletes included (final reviews 5 and 6, R7, F2-del) |

## E. What reaches an agent

| # | Channel | Rule |
|---|---|---|
| E1 | `describe_model`, `describe_entity` | only entities, fields, relationships and actions the principal may see |
| E2 | Rows from `query` / `get` | only visible fields; secret fields masked; FKs to secret keys masked |
| E3 | Diffs | (owned fields are fields of their owner, ADR 0027) only visible changes; secret keys and FKs to secret or unreadable keys masked; agents learn only THAT there are other changes |
| E4 | ChangeSet status and reason | reasons that describe the database are marked people-only; agents get one generic text |
| E5 | Errors | only messages written for people; same message for "unknown" and "not allowed" |
| E6 | Tool list | the agent profile ∩ the user's rights |
| E6a | An agent's suggestion that would create, change or delete a row of a read-only entity (also a derived class, a link table with it at one end), through any action | RR at propose and at preview, by name when the agent may know the entity, else the generic text; again at apply by what is declared then. A person's own suggestion: S. A read-only field: never a direct edit, an action of the app may write it ([ADR 0033](../adr/0033-read-only-for-assistants.md), `ReadOnlyForAssistantsOnEveryProvider`) |
| E7 | Effects | kind: yes; description: only if the action marks it safe; payload: never |
| E8 | Applied diff and real keys | as E3; real ids of hidden rows masked |
| E9 | Other people's ChangeSets | only ChangeSets whose author is the agent's subject |
| E10 | Physical table and column names | never; semantic names only. A row the action chose (not the agent) that is missing or outside the scope is named for people only; agents get the generic text (sprint 2, T4b.3) |
| E12 | Rows outside the subject's row scope | answered exactly like missing rows; refused in writes and approvals. A row of a join table is its two ends (and, re-pointed, the end it left), in reads, writes and approvals; `VisibilityGrid` asks every kind of row at every place (ADR 0006) |
| E13 | Event payloads | no field values; handlers read diffs through a view with their own principal |
| E14 | `Ref` to a hidden row | S: agents see only the kinds of effects, never descriptions or payloads (AgentView) |
| E11 | Human approver | may approve only if they may read every changed entity and see every changed row (row scope); rejecting, applying and taking back ask the same row rule; field-level rights are v0.2 |

## F. Side channels (oracles)

| # | Channel | Rule |
|---|---|---|
| F1 | Empty diff after writing a guess | agents cannot write secret fields |
| F2 | Exists / not found by a secret key | agents cannot address rows by a secret key |
| F3 | Filter or sort by a secret field or an FK to a secret key | refused |
| F4 | Different errors for "hidden" and "unknown" | one message |
| F5 | Hidden changes | only "there are changes you cannot see", never how many |
| F6 | Timing | L |
| F7 | Refusal texts that depend on hidden data | one generic text for agents; details to people and the audit |
| F11 | "Outside your scope" vs "not found" | one answer |
| F9 | Stale/Applied as a "data changed" signal | L |
| F10 | Uniqueness violation as an existence oracle (app action writes agent input into a secret unique column) | L for app actions; `update_fields` closed |

## G. Providers

Every S, RS and RR row runs on SQLite, PostgreSQL 17 and SQL Server 2022 (Testcontainers). A row that behaves
differently on one provider is a bug until the matrix says otherwise.

| # | Row | Decision |
|---|---|---|
| G1 | Every row of A-F on three providers | required for 9 |
| G2 | Guard canary at startup on every provider | required; failing canary stops startup |
| G3 | Crash at every write (process dies at the N-th write) | required; what was answered survives |
| G4 | PostgreSQL partitioned tables in the fact check | partitions counted as their own tables; a declared trigger on a partitioned table is L (v0.2: `pg_inherits`) |
