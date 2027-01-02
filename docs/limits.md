# Limits: what is caught and what is not

Vetoable runs your own code twice: in a dry run, to show people what it would do, and at apply, to do exactly that. Two
guards make sure that code writes nothing outside the run. This page says what they catch and, just as plainly, what they
do not. Every line here is a test or a written limit in the [ADRs](adr).

## The network guard

**While an action runs** (the dry run and the apply), its code cannot reach the network. Every connection and every name
lookup is stopped *before* it happens: no connection is made, no byte is sent. The run ends with a plain reason, for
example: "Refund tried to reach smtp.example.com during a change. Send it through the outbox (outbox.Enqueue), which
delivers only after approval." No suggestion is made.

Caught: `HttpClient`, `SmtpClient`, MailKit, gRPC, RabbitMQ, Service Bus, Redis, raw sockets, DNS lookups, localhost and
sidecars — any managed connection or lookup on the action's flow, including `Task.Run`, `Parallel.ForEach` and
`Task.WhenAll` branches.

Allowed, and only these:

- **The run's own database connection**, which is opened before the run's transaction begins. Inside the run, any new
  connection is stopped: another `DbContext`, a raw connection, even a new connection to the same database.
- **Hosts you declared for reading** over HTTP (`AllowHttpRead("rates.example.com")` or `httpRead` in `vetoable.json`):
  `GET` and `HEAD` only.

Not seen in v0.1:

- work the action hands off its own flow: a background queue, a hosted service, `ExecutionContext.SuppressFlow`,
  `ThreadPool.UnsafeQueueUserWorkItem`, timers without context;
- native network code (librdkafka in Confluent.Kafka);
- UDP `SendTo` without a connect;
- named pipes;
- files;
- starting processes.

Send everything outside through `IVetoableOutbox`; it delivers after the change is applied. Analyzer VET010 warns about
direct senders in action classes.

**Jobs enqueued through a separate database connection** (a job library that keeps its jobs in its own storage) are outside the
dry run's transaction (the rehearsal): its rollback does not remove them. A new network connection is stopped, as above; a
write the guards do not see (a job store in a SQLite file of its own, work handed to another thread) stays. Enqueue jobs from
an effect handler: [Actions that send email, call another service or enqueue background jobs](recipes/side-effects.md).

**A stopped thread stays stopped.** The thread that tried to connect is parked before its connect and stays blocked, with
any lock it held, until the application restarts. After 4 such threads, Vetoable refuses every new suggestion ("restart the
application") and `/health` is degraded.

**The startup check.** At every start Vetoable proves the guard works in this process (a connect and a lookup inside a test
run must both be stopped). If they are not, the app does not start. An app with event sources switched off
(`EventSourceSupport=false`) cannot run Vetoable.

## The command guard

Inside a run, only `SaveChanges`, LINQ queries and key generation of the run's own `DbContext` may reach the database.
Raw SQL (`ExecuteSql`, `FromSql`, `SqlQuery`), `ExecuteUpdate`/`ExecuteDelete`, Dapper, another `DbContext`, or a command
interceptor's own connection are refused before they run.

- **SQL Server**: each command is matched to the run's connection.
- **PostgreSQL**: a command passes only while the run's own connection is executing an EF command of this run. A deliberate
  race — the action's own code starts a raw command on another connection at the very moment EF's command runs — is not
  excluded. It is detected: the run fails ("a command on another connection ran during this EF command and may have written
  outside the run") and `/health` is degraded.
- **SQLite** has no command events. It relies on its fact check: before commit, the database's own count of changed rows must
  equal what EF sent, and other connections wait behind the run's write lock.

Command interceptors that rewrite SQL, and Npgsql tracing filters that drop Vetoable's commands, are not supported.

## What a dry run costs a live database

A dry run runs the action on the real database, inside a transaction that is always rolled back.

- **Locks.** While the action runs, the rows it changed stay locked. Sessions that want to write them wait, and on SQL Server
  without snapshot isolation sessions that read them wait too. The wait ends when the run ends and is rolled back. Read
  committed snapshot is a setting of your own database that keeps readers from waiting; Vetoable does not set it.
- **No time limit of Vetoable's own.** Vetoable sets no time limit and no lock timeout on a dry run. What bounds it today is
  your own command timeout, for each command, and the request's cancellation token, which the action receives. An action
  that does not pass the token on runs to its end. Keep actions short, and do not propose long batch work as one action.
- **Numbers are not given back.** The dry run really inserts its rows. SQL Server and PostgreSQL do not give identity and
  sequence numbers back on rollback, so numbering can show gaps: do not use such numbers where gaps are not allowed
  (document numbers). SQLite was not checked.

## The built-in assistant's proposal limit

The built-in assistant may make at most 5 suggestions per run, and 20 per assistant per hour (`AgentLimits`). The hourly
count is kept in memory, per process: it starts again when the process restarts, and several processes each count their
own. Counting from the database is planned for v0.2.

## Interceptors and entities that stamp time or user

If your `DbContext` has a `SaveChanges` interceptor that sets `CreatedBy`, `LastModified` or a version, a framework sets a
`ConcurrencyStamp` (Identity, ABP), or an entity takes `DateTime.Now` in its constructor (eShopOnWeb's `Order`), the dry run and the
apply write different values. **Declare those fields stamped** and the change is not Stale because of them
([ADR 0028](adr/0028-fields-the-app-stamps-on-every-save.md)):

<!-- snippet: samples/Examples.Tests/StampedFieldsPageTests.cs#stamped -->
```csharp
[Stamped(StampKind.Time)] public DateTimeOffset? LastModified { get; set; }
[Stamped(StampKind.Person)] public string? LastModifiedBy { get; set; }
[Stamped(StampKind.Token)] [ConcurrencyCheck] public string ConcurrencyStamp { get; set; } = "";
```

or in `vetoable.json`, for an entity class `Ticket`:

<!-- vetoable-json: stamped-fields -->
```jsonc
"entities": {
  "Ticket": {
    "fields": {
      "LastModified": { "stamped": "time" },
      "LastModifiedBy": { "stamped": "person" },
      "ConcurrencyStamp": { "stamped": "token" }
    }
  }
}
```

CI runs both through an app whose `DbContext` has such an interceptor: the suggestion shows "(set when applied)" for the
three fields, the apply by another person writes its own stamps and is not out of date, and the same app without the
declaration ends out of date. `vetoable init` suggests the usual names (`LastModified*`,
`Updated*`, `Modified*`, `Created*`, ABP's `CreationTime`, `CreatorId`, `LastModificationTime`, `LastModifierId`, `DeletionTime`,
`DeleterId`, the deletion ones only when the entity has its own `IsDeleted` flag: without a flag the timestamp is the deletion and stays an ordinary field) and every concurrency token the app sets. Every row the run writes is on the card: rows that only get their stamps updated are folded into one line per entity type (a button that opens them), and a stamp that goes from empty to set (or back) is never folded. Do not declare a field that carries state (`ExpiresAt`, `LockedUntil`, `PublishedAt`, an assignee) as stamped: its value is not compared, only its kind is checked. A stamped field a global query filter reads stops startup. Approvers see "(set when applied)" instead of a value; the fingerprint leaves it
out; Vetoable still checks, in every run, that a stamped time is near the clock (or the one `IVetoableValues.UtcNow()` recorded), that a
stamped person is the author, an approver or the one who applied it, and that a token is a Guid, a number or bytes. A `token` is accepted only for a property EF Core knows as a concurrency token. A stamped-only write to any row is not in the approval; it is checked by kind and shown in the applied diff. At startup Vetoable
names the interceptors it sees (a warning that does not degrade `/health`).

What this does **not** do:

- A stamped field's *old* value is not compared, so a row whose stamp only changed behind an approval's back is not noticed; every other
  field of the row still is.
- A name is never stamped by itself: only a declaration makes it so. A key, a foreign key, a money field and a direct edit cannot be.
- A time the app computes from something else (a due date), or a person written in another form than the check knows (an email where
  the interceptor was given an id), fails the check. Take such values from the app's own rules, or from `IVetoableValues`:

<!-- snippet: samples/Examples.Tests/StampedFieldsPageTests.cs#values -->
```csharp
var now = values.UtcNow();       // recorded in the dry run, replayed at apply; real time outside a run
var person = run.ActingAs?.Subject.Id;  // VetoableExecutionContext: the author, never the approver; null outside a run
```

`values` is an `IVetoableValues` and `run` a `VetoableExecutionContext`, both taken as constructor parameters of the class
that has the action.

`volatile` in `vetoable.json` still applies only to rows a change inserts and, outside event-log tables, only to Guids
([ADR 0021](adr/0021-values-that-differ-every-run.md)).

## Owned types and shapes Vetoable cannot show

Written down in [ADR 0027](adr/0027-owned-types-and-shapes-we-cannot-show.md).

- **Shown:** `OwnsOne` in the owner's table or in a table of its own (also optional, and nested), and single-level complex types.
  A field is a field of its owner, by path: `Order.ShipToAddress.Street`. `[Sensitive]` on the owned class or an entry in
  `vetoable.json` (`"ShipToAddress.Street": { "sensitive": true }`) masks it on the card, for agents, in the audit and everywhere else;
  `vetoable init` suggests it by the same name rules. Until marked, an owned field is shown, like an ordinary field.
  Take back works for inserted, changed, added and removed owned rows.
- **Not shown, never applied unseen:** a collection of owned rows (`OwnsMany`), an owned or complex type in a JSON column (ASP.NET Core
  Identity's passkeys, ABP's `IdentityUserPasskey`), a complex collection, a nested complex type. The app starts (one note per shape at
  startup, in `/health` and the log); an action that **writes** one is refused in the dry run with a message for people, and nothing is
  stored. Reading the entity is not affected, and its other columns are shown and proposed as usual. Showing these as paths is v0.2.
- **Take back** finds a row past the app's query filters (a soft-deleted row) and creates a row through a non-public parameterless
  constructor. An entity with only a constructor that takes arguments is refused with that reason.
- A change recorded before ADR 0027 that names an owned row as an entity of its own (`Address 4`) is still taken back by hand.

## What the row scope sees of a row that does not exist yet

A row scope on a row a change *creates* is evaluated in memory on the values the change proposes (it fails closed: a value it cannot give
leaves the row not visible). Two narrow residues remain:

- A scope that reads a **collection through a parent** (`!o.Customer.Bans.Any()`) sees that collection **empty** for the new row.
- A volatile or stamped **text** field holds the literal `(set when applied)`, so a **negated** comparison on it passes
  (`o.Region != "X"` is true).

Scope on fields of the row itself, or on the scalar fields of its direct parent (a foreign key and the parent's own columns), not on a
collection of the parent or on a field the app stamps.

## Tenants and frameworks

- **One tenant per deployment.** Vetoable's own tables (suggestions, audit, outbox, questions) have no tenant column. A multi-tenant
  app (ABP's `IMultiTenant`) is supported as one deployment per tenant, or a database per tenant, with Vetoable's tables in each; or with a
  row scope on the tenant column ([Row scope and reading](#row-scope-and-reading)). The audit log and the review record are global rights.
- **Take back and query filters.** A take-back looks for its row with the app's query filters on and, only if they hide it (soft delete), past them, by the key of the original change. A host that relies on an EF tenant filter without a Vetoable row scope can therefore have a row of another tenant written by a take-back whose original named it. Declare a row scope for tenant data.
- **ABP needs three app lines and a unit-of-work bridge** until there is an adapter: `modelBuilder.AddVetoable()` in `OnModelCreating`
  (ABP replaces EF's model customizer), a scoped `DbContext` (`AddAbpDbContext` registers it transient, and an action then sees another
  instance than the run), and `[RemoteService(false)]` on the action classes. An action that uses ABP's repositories runs in ABP's own
  unit of work, which uses a different context than the run's: it is refused ("another DbContext") until the app hands the run's
  context to a new unit of work. An action that uses the context directly skips ABP's audit properties and soft delete.

## The audit chain

- **The chain can be rewritten as a whole.** Someone with write access to the database who edits an entry and recomputes every
  hash after it is not detected by the chain alone.

## Upgrading Vetoable's tables

Written down in [ADR 0025](adr/0025-vetoable-upgrades-its-own-tables.md). In short:

- **What an upgrade does.** One step per schema version, each in one transaction with the version stamp (PostgreSQL, SQL Server
  and SQLite all run DDL inside a transaction). A step only adds tables, columns (nullable or with a default) and indexes, and
  fills new columns from data already stored. It never changes a field the audit hash covers, so the log verifies afterwards.
  A crash in the middle leaves the old version, whole; the next start runs the step again.
- **Who runs it.** The app, at startup, by default. With `UpgradeTables = false` it stops with a message that names the script;
  `vetoable upgrade --script [--project <dir>] [--output <file>]` writes the SQL of the pending steps for your DBA. It
  starts your app, as `init` does: Vetoable runs no upgrade, creates no table and starts no sweeper or dispatcher in that run,
  but your app's own startup code (migrations, its own services) still runs. Run the script as one script, once.
- **Two instances** starting at once: one runs the step, the other waits for it and carries on.
- **Older instances.** Stop them before the new version starts. An old instance that keeps writing leaves the columns the
  step added at their defaults for its rows. Those rows are **not counted in the review record** until the next start of the new
  version, which fills them from their stored JSON (each start looks only at rows with an empty `ActionName`, through its index;
  not when `UpgradeTables` is off).
- **A very large audit table** makes a step's fill one long statement; the upgrade allows it ten minutes per command.
- **Newer than the library:** the app stops and writes nothing. **Before schema version 4:** only pre-release builds wrote
  those, no upgrade exists, and the app stops without changing anything.
- **Export first.** Vetoable never asks you to remove its tables. If you ever replace them yourself, export the log first. With
  the app running, an auditor can export it as JSON lines (`GET /vetoable/audit/export`). With the app stopped, use the
  database's own tools: `pg_dump --schema=vetoable`, `bcp` or a `SELECT` on SQL Server, `sqlite3 <file> .dump`.
- **The in-memory store** has no tables; there is nothing to upgrade.

## What verification does and does not catch

`GET /vetoable/audit/verify` (one suggestion, or the whole log) and the last line of the export
([ADR 0029](adr/0029-evidence-formats-version-2.md)).

**It catches a partial edit:**

- an audit entry changed, removed from the middle, or re-linked;
- an entry written by a later version of Vetoable (an event or a hash version this one does not know) is said as that, not
  as tampering: this version cannot check that suggestion, and apply refuses to act on it and changes nothing until the app
  runs a version that knows it;
- the last entries of a chain removed, or a whole chain removed, including entries that move no version (questions, a
  package's own entries): every chain has a head, written with each entry;
- a stored suggestion that is not the one its entries describe: its diff (the names people read included), fingerprint,
  status, approvals, applied diff, origin and trial mark, required approvals, action and arguments, author, initiator, expiry,
  what it takes back;
- the store's copies of a suggestion's fields that say something else than the suggestion: the columns (status, author,
  agent, action, the trial mark that the review record counts by, the times) and the record index.

Apply makes the same comparison for its one suggestion before it writes: a suggestion edited after approval is refused and
ends as failed, it is not applied and found later.

**It does not catch:**

- **A consistent rewrite by someone who can write to the database**: a suggestion, every entry of its chain, its head and its
  columns rewritten together, or a suggestion removed with its entries and its head. Nothing inside the database can show
  that. Until Vetoable can anchor the log outside it, keep the export (`GET /vetoable/audit/export`) somewhere the database's
  administrators cannot write, and compare.
- **The text of questions and answers** about a suggestion. That a question was asked and answered is in the chain; what was
  said is not.
- **Outbox rows before delivery**: an effect's text or payload edited in the outbox after the apply and before it is sent.
  (What was approved is in the applied diff, which is covered; the copy waiting to be sent is not.)
- **The built-in assistant's run records** (its steps and what it read).
- **On a suggestion:** `statusReason` beyond the reason in its entry, the apply attempts and the next attempt time, what moved
  when it went out of date, `applyRequested` (it only asks for what the approvals already allow), and the claim of the runner
  that is applying it (it only says who may run now; what is applied is still what the chain describes).
- **The export alone does not prove completeness.** Its last line is the server's own verify; a reader of the file can
  recompute every hash, but needs the suggestions and the heads to see that something is missing at the end.
- **Entries written before version 2** (development databases only) are checked by the old rule, in which a `|` inside a
  value could be read as the end of it. A chain never goes back to that rule once it has a version 2 entry.

Two costs: a verify of the whole log reads all of it inside the request and keeps about half a kilobyte per suggestion in
memory while it does; and a store of your own that does not keep heads or copies (`IAuditChainHeads`, `IStoredCopies`) is
verified only as far as its chains and suggestions go.

## Approvals and apply

- **An approval cannot be taken back.** With auto-apply on, the last approval applies at once. With it off
  (`AutoApplyOnFinalApproval = false`), a mistake found after the last approval and before anyone presses Apply cannot be
  stopped by the approvers: nobody can reject or withdraw an approved suggestion. What to do instead: do not press Apply and
  let it expire (seven days by default; shorten the policy's time to live if that is too long), or, if it has been applied,
  take it back. A person who approved may still reject while it waits for more approvals; both decisions stay in the record.
- **Ids are compared byte for byte.** "The author never approves their own" compares the author's id with the approver's
  exactly. If your identity provider can hand the same person two spellings of an id (`Priya` and `priya`, an alias, an
  email in two cases), that person can approve their own suggestion. A host must give Vetoable one canonical id per person:
  normalise it where the principal is made (the `sub` claim, or your `Principal` factory), before it reaches Vetoable.
- **A direct side effect at apply can repeat after a failure, not otherwise.** One runner applies a suggestion at a time:
  the request with the last approval, a person pressing Apply, the background apply and other instances of your app take a
  claim on the suggestion before the action's method runs, and one that comes late runs nothing and gets the first one's
  result. So without a failure the method runs once in `Apply` mode. It runs again only after an attempt that did not finish:
  it failed for a passing reason (a deadlock, a timeout) and is tried again; someone asked a question about the suggestion
  at the very moment it was being applied and the apply lost its last write to it (it is then run again at once, up to four
  times, on PostgreSQL and SQL Server); your execution strategy (`EnableRetryOnFailure`) ran the transaction again; the
  request was cancelled; the app stopped in the middle of the apply; or the method was still running when its claim ran out (`VetoableOptions.ApplyLease`, 2 minutes by
  default: set it above your slowest action). The rows are applied once in every case. Something the method does directly
  (the recipe's last resort) has happened each time it ran, so send through the outbox what must not repeat
  ([recipe](recipes/side-effects.md), [ADR 0032](adr/0032-one-apply-runner.md)).
- **After a crash in the middle of an apply the suggestion waits.** The claim of the runner that died holds until its time
  is up (`ApplyLease`); then the background apply finishes a suggestion that was applied automatically, and one that a person
  applied waits for a person to press Apply again. Instances compare the claim's time with their own clocks, so clocks that
  differ by more than `ApplyLease` can let two runners overlap.
- **A request that finds the suggestion being applied waits up to 10 seconds** for the runner that has it and answers with
  that runner's result. That holds for a press on Apply, for an approval that applies at once, and for your own call of
  `ChangeSetService.ApplyAsync`. After 10 seconds it answers with the suggestion as it is, still approved, and a reason the
  card shows: "This is being applied right now, so nothing was started a second time. If it still says approved in about
  2 minutes, press Apply again." The reason is on that answer only; a card read later says approved until it is applied.
  So after a crash in the middle of a person's apply, Apply cannot be pressed with effect until the claim's time is up.
- **A claim holds for at most an hour.** `ApplyLease` is at least 1 second (with less the app does not start: no claim
  would hold) and at most 30 minutes, and a stored claim that ends more than an hour
  from now (a clock that jumped, a row edited by hand) is read as no claim, so nothing can hold a suggestion longer.
- **A store of your own** gives the one-runner promise only when it implements `IApplyClaims`, and a store that wraps the
  built-in one only when it passes that interface through ([extending](extending.md)). Without it two applies of one
  suggestion can overlap: the rows are still applied once, the method can run in both. With background work on, Vetoable
  warns about such a store at startup and on the settings page.
- **An adapter that writes through `EvidenceTableWriter` takes no claim** (`Vetoable.Evidence`, preview). A suggestion applied
  that way must be applied by one process only: the writer does not take the claim above and does not look at one the host's
  runner holds; a write of its own ends such a claim. If two processes apply the same suggestion at once, one of them records
  Applied; the other gets `false` and must roll back its transaction. Its data change goes with it only if the data was changed
  in that same transaction; anything else it did has happened. Nothing in the tables keeps the host away: an approved
  suggestion with apply requested is due for the host's background apply whoever wrote it. So do not let the host apply
  (auto-apply, the background apply, a press on Apply) what an adapter applies
  ([ADR 0034](adr/0034-neutral-evidence-package.md)).
- **`EvidenceTableWriter` enforces no rule of the lifecycle.** It writes the transition it is given: it does not check that
  the status may change that way, that the approvals are enough, that the approver may approve, that the suggestion has not
  expired, or that the fingerprint still matches. `ChangeSetService` checks those in the host, and its check before an
  apply does not run in an adapter. The adapter is responsible for calling the writer only for what the host approved. The
  writer refuses only arguments that do not belong together (another suggestion's entry or event, a skipped version, no
  open transaction).
- **"Busy, try again."** When an apply fails for a passing reason and the database then also refuses the write that records
  the attempt (a second deadlock), Vetoable tries that write a few more times. If it still cannot be written, nothing is: the
  suggestion stays approved and can be applied again, and the caller gets a 503 that says it is busy.
- **Rights are asked again inside the apply transaction.** Your authorizer is then called while that transaction is open. If
  it reads, through its own connection, rows that the same action is changing, it waits for the apply on databases that lock
  readers (SQL Server without snapshot isolation) until the command times out, and the attempt fails. Keep rights in tables
  that actions do not change, or read them under snapshot isolation.

## Packages

[Extension packages](extending.md) run in the app's process, as trusted as the app's own code. The core decides what the extension points can express, and a package cannot approve, widen a right or change a limit through them; it cannot stop code in the same process from calling public methods, so install packages you would read. A package's tables are additive like Vetoable's own: a destructive change needs an export and a decision by a person. Taking a package out leaves its tables, its stamp and its audit entries where they are; the entries still verify and show their event names. A trial suggestion is never applied, by design.

## Elsewhere

- Values Vetoable cannot show (pgvector `Vector`, spatial types) are shown as `(not shown: type …)` and are not compared at
  apply ([ADR 0019](adr/0019-what-the-eshop-trial-changed.md)).
- Values new on every run outside the volatile rules and the declared stamped fields still make a suggestion out of date
  ([ADR 0021](adr/0021-values-that-differ-every-run.md), [ADR 0028](adr/0028-fields-the-app-stamps-on-every-save.md)).
- A time is shown as the database keeps it. A `DateTime` column of SQLite or SQL Server, and PostgreSQL's `timestamp without
  time zone`, keep the clock time and no kind: `DateTime.UtcNow` reads `2026-01-02T03:04:05.0000000` on a card, without `Z`.
  PostgreSQL's `timestamp with time zone` gives the kind back and reads with `Z`.
- Read-only for assistants is about entities. A field marked read-only is never a direct edit, but an action of your app that
  writes it is not stopped, and a join entity with a class of its own is an entity of its own: declare it read-only itself
  ([ADR 0033](adr/0033-read-only-for-assistants.md)).
- An email that was sent cannot be called back: a change that sent messages can be taken back only if its action declares
  another action to take it back (the `undo` key in `vetoable.json`).
- An event of a rejection carries the reason the person typed, as stored ([ADR 0005](adr/0005-lifecycle-and-events.md)): it
  is free text and may name a record. Your own event handlers get it as it is; people's windows get it through the masking
  of [ADR 0016](adr/0016-data-for-the-windows.md) §16, and assistants only with `ShowRejectReasonsToAgents`.
- The live event stream's cursor (`/vetoable/events`, `Last-Event-ID`) is the audit Seq of one store, not bound to it: a
  client kept across a store switch on the same URL (a tenant change with `Partition`) must reconnect without
  `Last-Event-ID`, or it may skip the new store's first events.
<!-- release-status:start (publication day: docs/release/publish-checklist.md, step 7c, replaces this block) -->
- .NET Framework 4.8 with Entity Framework 6: planned next after this release (Entity Framework 6 on modern .NET first, then .NET Framework 4.8). If you need it, write to us (hello@vetoable.dev); that is how it gets prioritised.
<!-- release-status:end -->

## Row scope and reading

A row scope (`AddRowScope`) decides who sees a suggestion: a person sees it only if they asked for it, or may approve it and
see every row it changes, deletes or creates ([who can do what](who-can-do-what.md#who-sees-what)). What it does not do:

- **These are global rights; a row scope does not narrow them.** Reading the audit log (`CanReadAuditAsync`: the whole log, its
  check and its export), viewing assistant runs (`CanViewAgentRunsAsync`: a run's steps hold what the assistant's tools returned),
  the review record (`CanViewReviewRecordAsync`: the counts per assistant and action; only the reasons follow the row scope) and
  administering (`CanAdministerAsync`). Give them only to people who may read everything, in every tenant.
- **Event ids are a global sequence.** On `/vetoable/events` a person's ids skip the events they may not see, so a gap shows that
  other activity exists. It shows no content.
- **A row that does not exist yet is judged by running the scope in memory on the proposed values** (with the parents it points
  to, read from the database). A scope that uses a database-only function, a parent that is itself new in the same suggestion,
  or a value only the database makes (a default, an identity key) cannot be run: the row is hidden from everyone whose scope
  covers that entity, the author excepted. In-memory text comparison can differ from the database's collation.
- **A row an applied change deleted is judged by what it was.** The suggestion that deleted it holds its last values, and the row
  scope is run on those in memory, as for a row that does not exist yet (with the same residues: a database-only function or a parent
  that is gone too cannot be run, and then the row is hidden; while the delete still waits, a stamped value reads "(set when applied)"
  and cannot be run either - once applied the diff holds the real value; a column the class does not have (a shadow tenant column)
  and a date-only or time-only value cannot be run at all). So whoever saw the row still sees the suggestion, unless the scope is one
  of those shapes: then an applied delete is hidden from everyone whose scope is a rule. A delete that still waits is about a row
  that is there, and the database answers for it, whatever the scope's shape. If a later row holds the old key (the row under the key
  no longer holds the values the change recorded), both the row that is there and the deleted one must be in scope: when the deleted row cannot be judged in memory, the suggestion
  is hidden from everyone whose scope is a rule (the one who asked still sees it). The same holds for a delete that still waits
  when its row was changed meanwhile: it can only end out of date. A row that was only
  changed by a suggestion and deleted later by another is still outside every scope.
- **Row sight is not asked again at apply for the approvals already given.** When the change is applied, each approver's right is
  asked again, and the rows the change creates or changes are checked against every approver's scope. The rows it deletes, and a
  row scope that moved between the last approval and a later apply (with auto-apply off, or the sweeper applying after a failure),
  are not asked again.
- **Taking back a delete** works only for a row the app keys itself. A deleted row whose key the database makes, or one with owned
  parts kept in tables of their own, cannot be put back: the card says so in words and offers no Take back. The same for a change to
  a row of a table without a class of its own (a link between two records).
- **Old values after a move into scope.** A person sees the "before" values of an applied change if the row is in their scope
  now, even when the change is what moved it there. The before-image is not tested.
- **A foreign key in a row the person may see** (a new `Refund.OrderId`) still shows the key of a row they may not. A row of a join
  table is the exception: it is seen only with the rows at both of its ends, the one it was re-pointed from included.
- **Vetoable's own tables have no tenant.** Use a row scope on the tenant column, or one store per tenant (`Partition`).
- **Cost.** Asking the scope is one database query per changed row of a scoped entity, once per suggestion per read (a list, a
  card and its buttons share the answer). A list page of 50 suggestions of three rows is up to 150 queries. A join row costs one
  query per end. A take-back also asks the rows of the suggestion it takes back, at every level. On a card of a waiting suggestion,
  with the `Vetoable:Approvers` list, the rule runs once more for each person on the list (to name who may still approve).
- **A take-back is hidden with its original.** Someone who does not see every row of the suggestion that was taken back does not see
  the take-back, even when every row the take-back itself changes is theirs. A chain of take-backs is followed 32 levels; a
  thirty-second take-back of a take-back is refused, in words.
- **Tables without a class of their own.** A many-to-many join table is judged by the rows at its two ends, and by a scope declared
  for it by name as well (`AddRowScope("OrderTag", ...)`). A class-less table with no foreign keys has only the scope declared for it
  by name: in an app that declares any row scope, an undeclared one is hidden from everyone and writes to it are refused with a
  sentence that says to declare a scope (or `AllRows("...")`) for it. A scope cannot be declared on the shared type.
- **A child scoped through its parent is judged by the parent as it is now**, also for a row a change creates or deleted: the parent
  is read from the database when the question is asked, not as it was when the suggestion was made.
- **List cursors.** When a page ends inside a run of suggestions the reader may not see, its cursor is sealed with ASP.NET Core
  data protection (the host's key ring). Without data protection registered, the list ends there instead, and the app says so
  once at startup: a reader can then miss visible suggestions that lie beyond five store pages of hidden ones. Call
  `services.AddDataProtection()`; on a farm, give every instance the same key ring, or a cursor sealed by one instance is
  refused by another.

## The audit chain can be rewritten as a whole

The audit chain is hashed entry to entry, and each suggestion's chain has a head (how many entries and the last number). Someone with write access to the database who edits an entry and recomputes every hash after it, and the head, is not detected by the chain alone. Keep a copy of the chain's heads and the audit export somewhere that person cannot write (an append-only store, a log shipper, a signed export), and compare.
