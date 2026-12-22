# ADR 0011: One line in, one line out - the client's code is not touched

Status: accepted (2026-12-09). Sprint 4, epic E9b (T9.5-T9.9). Founder's decision of 08.12.2026 (ROADMAP §30). Upgrading Vetoable's own tables between versions: [ADR 0025](0025-vetoable-upgrades-its-own-tables.md).

## Problem
Today a host adds `modelBuilder.AddVetoable()` to its DbContext, an authorizer, attributes on its classes, and Vetoable's tables end
up in its migrations. Every one of these is a change to the client's code, and taking Vetoable out means undoing all of them.

## Decision

### 1. One line
`builder.Services.AddVetoable<AppDbContext>();` is the whole setup. Everything else is optional and lives in `vetoable.json` or
in the host's own configuration (`Vetoable:*`), never in the client's classes.

### 2. Tables without the client's model code or migrations (T9.5)
- `AddVetoable<TContext>` adds Vetoable's entities to the context's model through EF's `IModelCustomizer`
  (`ConfigureDbContext<TContext>`), not through `OnModelCreating`. They are mapped `ExcludeFromMigrations`, so the client's
  `dotnet ef migrations add` never sees them. A host that already calls `modelBuilder.AddVetoable()` keeps working (the
  customizer adds nothing twice).
- Vetoable creates its own tables in the `vetoable` schema when they are missing, once per database, before the first read or
  write: a private context with only Vetoable's entities, on the app's own connection settings (`CreateTables`). In a database
  without any table it refuses instead (the app's schema comes first): its tables would make the app's `EnsureCreated` think
  the schema exists (S4-4).
- Taking the line out: the app's model has no Vetoable entities again and runs as before. The tables stay in the database
  (they hold the audit log, a record); dropping them is a deliberate act of the owner.

### 3. Safe defaults (T9.6)
Without any configuration:
- a signed-in person may propose; an agent may read and propose only on behalf of a signed-in person (an agent alone: nothing);
- approvers are the ids in `Vetoable:Approvers`; with none, nothing can be approved (fail closed) and startup warns;
- the author never approves (R2); only people approve and apply; agents never see sensitive fields;
- with no agent profile declared, every agent may use every action but undo (for a person, as above).
A host's own `IVetoableAuthorizer` (or `AddVetoableAuthorization`) replaces the default, registered before or after the line,
and then the default profile does not apply: an agent without a profile may do nothing (sprint 4 retro S4-1).
Vetoable's own bookkeeping in the app's model (the agent's conversations) is never an entity agents or people see (S4-2).

### 4. `vetoable.json` (T9.7)
A `method` names a method of the app (not of Vetoable or the framework). It runs at every proposal, in the dry run: it must
change data only through the app's DbContext and send mail and webhooks only through `IVetoableOutbox`, like an `[AgentAction]`.

Everything the attributes say can be said in `vetoable.json`: descriptions, hidden, sensitive and read-only fields, read-only
entities, action descriptions and approvals, agent profiles. Attributes stay optional. The same fact said differently in both
places stops startup with both values named.

### 5. `vetoable init` (T9.8)
Adds the one line to `Program.cs` and writes suggestions (with their source) into `vetoable.suggested.json` only: the whole
file as it would be with the suggestions kept (what `vetoable.json` holds already, plus the new entries). The app reads only
`vetoable.json`, and init never writes that file, so **no suggestion is in force until a person keeps it**: copies the entry
into `vetoable.json`, or renames the file when there is no `vetoable.json` yet. With nothing new to suggest it writes no file
and says so. It changes no class of the client. Acceptance: after `init`, `git status` shows `Program.cs`,
`vetoable.suggested.json` and the project file (VET010 as a build error, ADR 0018 §8) and nothing else.

Until 2026-12-19 init wrote the suggestions into `vetoable.json` itself (beside it only when the file had comments), so they
were in force from the next start, against the README's "nothing is on until you keep it" (found by the README walk on a
clean machine). The promise is the rule; the behaviour was the bug.

## Written limits
- SQLite has no schemas: an app table named `ChangeSets`, `Audit` or `Outbox` would be Vetoable's table; startup refuses it (sprint 5).
- vetoable.json is read from the app's folder first, then the working directory; startup logs which file (or that there is none).
- A host that replaced EF's `IModelCustomizer` itself must call `modelBuilder.AddVetoable()`. Vetoable keeps the host's customizer
  and startup says so when the tables are missing from the model (S4-3).
- The tables are created once per database and process: an app that drops and recreates its database while running (tests with
  EnsureDeleted) gets them back after a restart (v0.2: recreate on a missing table).
- `VETOABLE_INIT` is honoured in Development only; `vetoable init` starts the app so.
- Upgrading Vetoable's own tables between versions is Vetoable's job: [ADR 0025](0025-vetoable-upgrades-its-own-tables.md) (ordered additive steps, each with its stamp, before v0.1).
