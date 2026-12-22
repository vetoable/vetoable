# ADR 0004: Relational diff and the transaction as the boundary

Status: accepted v2.1 (2026-12-07; v2 check: approve with small changes, all 16 taken), after the design review (`strategy/retro/adr-0004-design-review.md`, verdict "approve
with changes", all 13 changes taken). Replaces the capture part of ADR 0002/0003; keeps their rules.
Every case has one decision in `docs/architecture/shape-matrix.md`; every decision is a test on SQLite, PostgreSQL 17
and SQL Server 2022.

## Problem

Three review rounds broke the same mechanism. Two construction choices caused almost every serious finding:

1. **We watched one ChangeTracker but promised the whole transaction.** Anything that wrote past it was unseen.
2. **We described data as CLR objects, not tables and columns.** Every EF mapping feature needed its own walk.

The design review added a third: **"before" came from EF's memory, not from the database** (detached updates, stubs,
lost updates at apply).

## Decision

### 1. Capture: one point, after everything that can change entities
- The diff is captured at the **first command with `CommandSource.SaveChanges`** of each SaveChanges of the run's
  context, from the entries EF is about to save (`IStateManager.GetEntriesToSave()`, DetectChanges off). By then
  DetectChanges and every `SaveChangesInterceptor` have run; nothing has reached the database. Real values of generated
  columns are read in `SavedChanges`. (`BatchReadyForExecution` was rejected: not raised for single commands, nor on SQLite.)
- This uses an internal EF API (EF1001). It is pinned by a contract test per supported EF major version.
- A failed SaveChanges inside a run fails the run, even if the action catches it ("actions must not catch database
  failures"): a savepoint rollback would otherwise leave rows in the diff that never happened. Cost, written: the usual
  "catch the conflict and retry inside the action" pattern is not supported in actions; Vetoable retries whole runs.

### 2. The diff is relational and its "before" comes from the database
- Unit (v0.1, see the status below): **entity row (entity + key) → mapped column → before/after**, with every value taken from
  the columns it is stored in and rows counted per table for the fact check. The full table → row → column unit is v0.2. Several SaveChanges merge per row: before from the
  row's first appearance in the run, after from its last (the approver never sees an intermediate before). Owned types in the owner's table, single-level complex
  types, TPH/TPT/TPC, table and entity splitting, join rows are all just columns of rows of tables.
- **A row is its entity and real key, never the object that wrote it** (final review 4). Each save resolves every entry to a row
  by key (a new row with a generated key by its placeholder, and by its real key once saved). One object may write several rows
  (a reused stub), several objects one row (after `Clear`); a row deleted and inserted again in the run is a change of that row.
  The key a row was written with is kept; row-scope checks and value re-reads never read keys from objects later, because the
  action may clear, detach or re-key them.
- **Before-image is read from the database** inside the run's transaction at capture time (one read per changed row; reading
  per table with `WHERE key IN (...)` is v0.2) for Modified and Deleted rows. The cascade check reads one query per foreign key
  and SaveChanges (final review 7); the cost of a change is linear in its rows (tested: 20 orders with 20 refunds each). A column is changed if the value sent differs from the value in the
  database. EF's OriginalValues are not used: the before of a column is the database's value when the column first appears in
  the change, in whichever save that is; a delete shows every column, so a row deleted after an earlier edit reads the database
  for the columns not seen yet (final reviews 5 and 6, R7, F2-del). This closes detached `Update(dto)`, `Remove(stub)`, stale
  originals, a second stub's initializers and hand-set originals.
- Values are provider values in the closed type set (ADR 0003). The **after-image is re-read from the database in
  `SavedChanges`**; if a non-generated column holds a different value than was sent (scale, precision, length, code page), the
  run is refused ("value does not fit column X"). No emulation of provider rounding.
- **Placeholders** `+n` only for (a) columns the store generates or that hold a temporary value (`IsStoreGenerated`,
  `HasTemporaryValue`), or (b) key and alternate-key columns whose generator is in the allow-list (Guid, sequential Guid,
  provider HiLo/sequence). Any other client generator (tenant, user, custom) is a normal value: shown and fingerprinted;
  determinism comes from the tape, otherwise Stale. Every FK column carrying a placeholder's value is a typed reference.
- The view for people (entity and field names) is derived from the relational diff through the semantic model. Physical
  table and column names never reach agents.
- The applied diff is the same structure with real values; hidden rows' real ids are masked for agents like any secret key.

### 3. The boundary is the run: one context, one connection, one transaction, one window
- A **run object** holds the context, connection, transaction and phase (`Action`, `Store`, `Closed`). It is the AsyncLocal
  value; guards check the object, not a flag. The action's DI scope is disposed **inside** the window, before commit or
  rollback. After `Closed`, any command carrying the run is refused (writes from `Dispose`, fire-and-forget continuations).
- **EF commands** on the run's flow from another context instance: refused (`CommandExecuting.Context` is not the run's).
  Allowed sources: SaveChanges, LINQ queries, value-generator reads (HiLo, sequences); everything else refused (ADR 0003).
  Vetoable's own commands (before-image reads, fact checks, store writes) are registered like EF commands.
- **Provider commands** (SqlClient `WriteCommandBefore`, Npgsql activity): every command EF sends is registered in
  `CommandExecuting`; any provider command on the run's flow that EF did not send is refused before it runs, on any
  connection, the run's own included (Dapper on `GetDbConnection()`). SQLite: commands on the run's connection are caught by
  the fact check below; another connection is blocked by the run's write lock (`BEGIN IMMEDIATE`).
- **Fact check before commit**: the database's own count of rows the transaction changed must equal the count of rows EF sent
  (summed per SaveChanges, not the final diff): PostgreSQL `pg_stat_xact_user_tables` per table, with partitions mapped to
  their parent through `pg_inherits`; SQLite `total_changes()`. SQLite with a declared trigger: per-table counts through
  `sqlite3_update_hook`, otherwise such tables are refused at startup.
  Catches triggers, rules, database cascades, Dapper on the run's connection. SQL Server: no equivalent; covered by the
  catalog check and the canary (below); a spike on `sys.dm_tran_locks` may add it later.
- **Propose vs apply**: propose rolls the run back and then writes the ChangeSet in its own short transaction; apply writes
  the ChangeSet, audit, events and outbox inside the run's transaction.
- **Phases**: Vetoable entities in the run's change tracker are refused in the `Action` phase; the fact check runs at the end of
  `Action`; only then the store writes ChangeSet, audit and outbox (`Store` phase). The store joins the run through an explicit
  contract (`ITransactionalChangeSetStore`, checked at startup) instead of an ambient AsyncLocal (B29).
- A nested run (an action calls propose or apply) is refused.

### 4. Apply isolation and retries
- Apply runs at `REPEATABLE READ` (PostgreSQL), `SNAPSHOT` if enabled else `REPEATABLE READ` (SQL Server), `BEGIN IMMEDIATE`
  (SQLite). With the before-image this makes "the before the approver saw" true at the moment of writing (no lost update).
- The whole run executes inside the context's execution strategy; capture, tape and counters reset per attempt (B23).
- Transient at apply: SQL Server 1205 (deadlock), 3960 (snapshot conflict), timeouts and connection loss; PostgreSQL 40001,
  40P01; SQLite `SQLITE_BUSY`/`SQLITE_LOCKED`. The ChangeSet stays Approved and is retried (ADR 0005). Business exceptions are
  Failed; `DbUpdateConcurrencyException` from the app's own tokens is Stale (B27).
- An unknown commit outcome (connection lost during commit): every retry starts by re-reading the ChangeSet; Applied wins.

### 5. Startup: the database catalog and a canary
- Catalog check per provider (`sys.foreign_keys`/`sys.triggers`, `pg_constraint`/`pg_trigger`/`pg_rules`/`pg_proc`,
  `pragma foreign_key_list`): database FK actions `CASCADE`/`SET NULL`/`SET DEFAULT` that the model does not know (also from
  tables outside the model; plain FKs are fine), user triggers (internal ones such as `tgisinternal` ignored), rules, VOLATILE functions mapped in the model, CUD stored procedures. Each is refused at startup unless the
  host declares it: `MarkTriggerSafe("Orders", writes: ["OrderAudit"])` — then the diff shows "+ trigger writes OrderAudit" and
  the fact check expects those tables.
- **Canary** (per data source / connection string, against a Vetoable table inside a rolled-back transaction): Vetoable sends a
  raw command on another connection, a raw command on its own connection, a bulk copy (`COPY` on PostgreSQL; on SQL Server only
  if `SqlBulkCopy` raises a command event — otherwise bulk copy is a limit and startup refuses known bulk libraries), and an EF
  command. Expected: the first three refused, the last allowed. Otherwise Vetoable
  does not start (or, if the host opts in, starts with that row downgraded to a limit, a warning at every start and a health
  check that stays Degraded). Tooling that wraps
  commands (profilers), the legacy `System.Data.SqlClient`, or tracing filters are caught here instead of silently.

### 6. Who the action runs as
- `VetoableExecutionContext.ActingAs` (and an `ICurrentUser` bridge for hosts) is the author in dry-run and in apply, never the approver
  (B22). The recipe for interceptors: take time and user from `IVetoableValues`. A `SaveChangesInterceptor` that does not is
  visible in the diff and makes apply Stale; startup warns when one is registered. Declare the fields it stamps (`[Stamped]`, `"stamped"`): [ADR 0028](0028-fields-the-app-stamps-on-every-save.md).

### 7. Effects refer to rows
`IVetoableOutbox.Ref(entity)` returns a typed reference to a row of the run; the payload carries it, the fingerprint covers it,
and the store writes the real key into the outbox payload at commit. Ids pasted into text without `Ref` stay a limit (Stale;
the hint "use Ref" is in the docs).

Implementation (sprint 2, X10): `Ref` returns a marker; it is bound to the row when the object is saved (or at once for an
existing row). The diff shows `{{ref Entity +n}}` for a new row with a generated key and the key itself for any other row, in
descriptions and payloads (JSON-escaped). The same placeholders come out at apply, so the fingerprint matches; the applied diff,
and so the outbox, carries the real key. A ref to a row the change does not save (never added, or added and deleted) is refused.
Outside a run `Ref` returns the row's key and needs it to be known (saved first). Agents see only the kinds of effects (E14). `Ref` is for effects: a Ref written into a column is refused with that reason
(sprint 3, retro B4).

### 8. Secrets are one rule over the EF model (agents)
A field is secret if it is `[Sensitive]` or not in the semantic model; a key is secret if any of its columns is secret; an FK
(with or without navigation, from the EF model) to a secret key is secret. For agents a secret field cannot be read, filtered,
sorted, written, or used to address a row. Refusal texts that depend on hidden data are one generic text for agents (details
to people and the audit). Agents learn only that a change has parts they cannot see, never how many. An approver must be
allowed to read every changed entity and see every changed row (row scope, ADR 0006), otherwise their approval is not
accepted; field-level rights for approvers are v0.2 (matrix E11).

### 9. Identity: machines by default (ADR 0003 §7, extended)
Adds Okta `cid`, Keycloak `service-account-`, Auth0 `gty`. Hosts with other IdPs pass their own rule.

### 10. ModelHash is for audit only (B35); stated, not enforced.

## Spikes

Done 2026-12-07 (SQLite, PostgreSQL 17, SQL Server 2022 in containers): blocking foreign provider commands before they are sent
(SqlClient listener, Npgsql activity listener), refusing a second context, SQL Server on Apple Silicon for local tests. The
design review proved: `BatchReadyForExecution` misses single commands; `GetEntriesToSave` on the first SaveChanges command sees
single commands, SQLite and interceptor changes; `total_changes()` counts Dapper on the same connection, triggers and cascades;
a second SQLite connection is blocked during the run's write transaction; `IsStoreGenerated` is the right placeholder test.
Still to spike while coding: SQL Server `sys.dm_tran_locks` as a fact check; whether `SqlBulkCopy` raises a command event.

## Limits (written, tested as limits)

Work handed off the async flow (`SuppressFlow`, background queues, timers) and side effects outside the database are side
effects (A13, A19) until the dry-run guard (v0.2) and the Normal-mode outbox (ADR 0005). SQL Server has no fact check: foreign
writes there rely on the provider guard, proven at startup by the canary. `+n` numbering order (false Stale only).
Polymorphic references without an FK. Case/whitespace in natural keys under case-insensitive collations. Timing side channels.
Stale/Applied as a "data changed" signal. Uniqueness violations as an existence oracle for app actions that write agent input
into a secret unique column (`update_fields` is closed).

## Consequences
- The capture is rewritten; rules and public API stay. `FieldChange` gains the row's table/column identity (people only).
- Apps with triggers, unknown cascades, stored-procedure CUD or bulk tooling must declare or change them before Vetoable starts.
- SQL Server tests run in CI on linux/amd64; locally on Apple Silicon through emulation.

## Implementation status (2026-12-08, after the final review)

Done and tested on SQLite, PostgreSQL 17 and SQL Server 2022: §1 capture at the first SaveChanges command, failed save fails the
run; §2 before-image from the database, after-image re-read, store defaults, placeholders and references (key parts and join
rows included), one change per row by real key (reused stubs, Clear/Detach, re-keying, delete and re-add; seeded random
action flows on three providers); §3 run object, command guard per flow AND per connection (SqlClient: the exact command on the run's connection;
Npgsql: one slot per EF command; while EF does transaction work only one whole transaction-control statement passes on SqlClient),
whole-text match for context-less sequence reads (any valid quoted sequence name), SQLite commit hook, transaction control by the runner only, closed window, nested runs, Vetoable tables, fact check (PostgreSQL per table
with partitions counted as tables, SQLite total changes and schema version); §4 isolation (SQL Server SERIALIZABLE without
SNAPSHOT), execution strategy around the run, the store and the canary, transient classes, unknown commit outcome; §5 catalog
(triggers, rules, FK actions, stored procedures, bulk libraries) and canary; §8 secrets for agents; §9 identity.

Not in v0.1 (written, not promised):
- The full relational unit (§2): v0.2. The entity-row unit is complete for the shapes v0.1 accepts; others are refused at startup.
- `ICurrentUser` bridge (§6): v0.2. Until then app code that reads the current user directly sees the approver at auto-apply.
- `IVetoableOutbox.Ref` (§7): first task of sprint 2 (before events about created rows reach the agent loop).
- `ITransactionalChangeSetStore` (B29): v0.2. v0.1 pairs the EF runner with the EF store only.
- `pg_inherits` mapping (G4): partitions are counted as their own tables; a declared trigger on a partitioned table is a limit.
- VOLATILE functions mapped in the model (A16): v0.2; until then a write inside such a function is caught by the PostgreSQL fact check.
- `SqlBulkCopy` on SQL Server (A14): a limit; known bulk libraries are refused at startup.
- Raw `DbTransaction.Commit()` through `GetDbTransaction()` (A14c): detected after the action, the run fails; rows it committed are a limit.

## File size exception (review A-5, 2026-12-09)
`DiffCapture.cs` (about 555 lines) stays one file, against the ~300-line rule. It is one state machine over one capture: the
rows by real key, the placeholders of generated keys, the references between new rows and the replay of the before-images
share private state on every save, and the order of those steps is what keeps the diff right (§1, §2 above). Split across files, each
part would need that state made internal and the order would no longer be visible in one place. It is revisited when the
capture gets a new kind of row; `ChangeSetService` was split instead (`ChangeSetService.cs`, `.Decisions.cs`, `.Apply.cs`,
one shared check for proposals and previews).
