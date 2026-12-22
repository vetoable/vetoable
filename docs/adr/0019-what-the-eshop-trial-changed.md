# ADR 0019: What the eShop trial changed

Status: accepted (2026-12-13). Sprint 6, v0.1 checklist item B. Design: eshop-fixes (founder's decisions 1-5 of 13.12).
Extends ADR 0003, 0009, 0011, 0016.

## Context
Vetoable was added to Microsoft eShop's Catalog.API without changing the library. Eight things got in the way: a `Vector`
column stopped the model, the build-time OpenAPI generator could not run, NuGet asked to upgrade four framework packages, an
agent changed a price through `vetoable.update_fields` past the app's own price action and its event, the app's own
transaction failed inside a dry run with EF's text, the app's integration-event log was open to agents, cards named records
by number ("Catalog item 99") and the reason a change was asked for did not reach the card.

## Decision
1. **A value Vetoable cannot show is not shown, and nothing stops.** A mapped property whose provider value is outside the
   closed set of ADR 0003 (pgvector's `Vector`, PostgreSQL `tsvector`, `inet`, `point`, a spatial type, a converter to such a
   type) is *opaque*. It is not in the semantic model, so agents never see, filter by or edit it. In a change people see
   `(not shown: type Vector)` for it: on a new or deleted row, and on a changed row as `(not shown: type Vector)` →
   `(changed, not shown: type Vector)`. Startup logs one line per opaque field. It is never compared after a save, its value
   is never fingerprinted (only that it changed), and a take-back of a change that touched it is refused (ADR 0009 §3).
   Keys and foreign keys of such a type still stop startup: a row must be named.
2. **Design-time hosts are left alone.** When the process is a design-time host - `GetDocument.Insider` (build-time OpenAPI,
   `Microsoft.Extensions.ApiDescription.Server`), the EF tools (`EF.IsDesignTime`, `ef`, `dotnet-ef`) - Vetoable's hosted
   services do nothing: no database, no provider, no model check. At a real start a hosted service builds the semantic model
   before the app takes requests, so a model Vetoable refuses stops the start instead of failing the first request.
3. **Our packages do not raise the app's framework packages.** Every package Vetoable depends on is referenced at the lowest
   version it needs (central package management in `src/Directory.Packages.props`, no floating `10.*`):
   `Microsoft.EntityFrameworkCore.Relational` and our own `Microsoft.Extensions.*` references at `10.0.0`. The MCP SDK
   (`ModelContextProtocol` 2.4.1) brings `Microsoft.Extensions.Logging.Abstractions` and `Hosting.Abstractions` 10.0.14,
   so the packages that include MCP (Vetoable.Mcp, .Agent, .AspNetCore, .Blazor) need those two at 10.0.14 or later. The
   minimums are listed in the README. A test restores a consumer pinned to them and fails on NU1109/NU1605.
4. **Direct edits are opt-in per field (`directEdit`).** `vetoable.update_fields` edits only fields marked
   `"directEdit": true` in vetoable.json or `[DirectEdit]` on the property, for agents and people alike. With no such field
   the action does not exist: not in the catalog, MCP, the API, profiles or the default profile. A marked field must be
   visible and editable (not hidden, read-only, a key or opaque), else startup stops. A change by `update_fields` that writes
   a money field gets the category `Money` (two approvals by default), from the model, whatever the action's own category.
   An optional `reason` argument carries the asker's reason to the card (§8). A profile (in code or vetoable.json) that
   names `vetoable.update_fields` while no field is marked gets a startup warning (`/health` Degraded): that agent has no
   field edit. Three warnings, never a block:
   - at startup, a note per entity that has direct-edit fields and an action whose argument refers to it
     (`[RefersTo<CatalogItem>]`): "CatalogItem: Price is edited directly and also through price.change. A direct edit does
     not run that action's rules or events.";
   - once per action and field, the first time a business action's dry run changes a direct-edit field, a warning in the log.
     Neither makes `/health` Degraded.
5. **The app's own transaction inside a run is refused with a plain reason.** EF refuses `BeginTransaction` on a connection
   that already has one (`RelationalStrings.TransactionAlreadyStarted`) before any interceptor runs, so there is nothing to
   turn into a savepoint. The runner catches exactly that error while its own transaction is the current one and refuses the
   run with "*Action X opens its own transaction (BeginTransaction). Vetoable's run owns the transaction: remove it from the
   action's path or open one only when Database.CurrentTransaction == null. Send messages after commit through the outbox.*"
   (for people; agents get the generic text). Analyzer **VET011** warns on `BeginTransaction`/`BeginTransactionAsync` in an
   action class or a class it takes in its constructor, next to VET010.
6. **The app's event-log and outbox tables are hidden from agents.** An entity is hidden automatically when its CLR type comes
   from MassTransit, DotNetCore.CAP, NServiceBus, Wolverine or eShop's `IntegrationEventLogEF`, or when its CLR type name or
   table name is exactly one of `EventLog`, `EventLogEntry`, `IntegrationEventLog`, `IntegrationEventLogEntry`,
   `IntegrationEvent(s)`, `Outbox`, `OutboxMessage(s)`, `OutboxState(s)`, `OutboxRecord(s)`, `OutboxEntry`/`OutboxEntries`,
   `Inbox`, `InboxState(s)`, `InboxMessage(s)`, `DomainEvent(s)`, or ends in `_outgoing_envelopes` / `_incoming_envelopes`
   (case ignored). `"hidden": false` in vetoable.json shows it again. Startup notes what was hidden and by which rule. People
   still see every row a change writes there.
7. **Records have names for people.** Each record in a card carries `displayName`: the value of the entity's display field
   when the change was made (`entities.X.displayField` in vetoable.json, else the first string property named `DisplayName`,
   `Name` or `Title`). Titles use it, always with the key, so two records with the same name differ ("Restock · Adventurer
   GPS Watch · #99"); without it they keep the label and key ("Catalog item 99"). Windows show the key next to the name in
   the diff too. A person who may not read that field (`PersonFieldPolicy`) gets `***` and the title falls back to label and
   key. On the change's own answer, while it waits, `displayNameNow` is the record's name now when it differs from the
   captured one (a rename meanwhile), like a field's `now`; the card shows "now: ..." next to it.
   It is captured in the dry run (the name before the change for a changed or deleted row, after it for a new one), stored
   with the diff and not fingerprinted: a rename between approval and apply does not make the change stale.
8. **The reason reaches the card.** `summary` is the action's argument named `reason` (any case) when it has one and it is
   not empty, else its first free-text argument, as before. An app passes the asker's reason by giving the action a `string?
   reason` parameter; an agent fills it like any argument. `vetoable.update_fields` has one.

## Behaviour changed
- `vetoable.update_fields` no longer exists by default. An app or profile that used it must mark the fields it edits
  `directEdit` (§4); until then startup warns, and proposals of it fail as an unknown action.

## Written limits
- An opaque value is not compared at apply: if only the opaque value of a row differs between dry run and apply, the change
  still applies. It is shown as changed, never what it became.
- Design-time detection is by the process's entry assembly and `EF.IsDesignTime`. Another tool that builds the host to read
  its services is not recognised; `VETOABLE_DESIGN_TIME=1` marks it.
- The automatic hiding uses library assemblies and exact names, no column heuristics: a log table with another name stays
  visible until vetoable.json hides it.
- A display name is the stored text of one field; a name built from several fields is not supported yet.
