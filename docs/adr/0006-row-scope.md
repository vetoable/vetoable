# ADR 0006: Row scope — an agent never reads through Vetoable, nor changes, a row its user could not

Status: accepted (2026-12-07, v2 check taken). Closes B9. Needed for security 9.

## Problem

Rights are per entity today. Many apps restrict rows ("a manager sees her region", "a clerk sees his branch's loans") in their
services, not in EF global query filters. An agent acting for Jordan can then read and change rows Jordan could never open in
the app (R10 broken per row). The same holds for approvers (E11).

## Decision

### 1. The host declares row scope per entity
```csharp
v.AddRowScope<Order>((user, orders) => orders.Where(o => o.RegionId == user.RegionId));
```
`IVetoableRowScope<TEntity>`: given the subject (a person, never the agent) returns a filter as an expression, so it runs in the
database. A scope can use the subject's claims through the user directory (ADR on ASP.NET Core). Child entities can inherit a parent's
scope through a navigation (`v.AddRowScope<OrderLine>(via: l => l.Order)`); `v.AllRows<T>()` says "no restriction" explicitly.

### 2. Where it applies (one place: the run and AgentView)
- **Reads for agents**: `query`, `get`, counts — the scope is added to the query before limits. A row outside the scope answers
  exactly like a missing row.
- **Action arguments that refer to rows** (keys declared on `[AgentAction]` parameters with `[RefersTo<T>]`, and every key
  argument of built-in actions) are checked against the subject's scope before the action runs. Reads that an action makes
  internally by other means are the app's code: a written limit (matrix A27).
- **Writes**: after capture, every row of the relational diff that maps to a scoped entity is checked in the database inside
  the run's transaction: its before-image (Modified, Deleted) and its after-image (Added, Modified) must both be inside the
  subject's scope. Otherwise the proposal is refused with one generic text for agents (RR). Checked again at apply (R8).
- **Approvers**: an approver must have every changed row — before-image and after-image — inside their own scope, otherwise
  their approval is not accepted (E11).
- **Global query filters** (v0.2, not in v0.1): the host will be able to say `UseQueryFiltersAsRowScope<T>()` when its filters already express the user's rows;
  the subject comes from `VetoableExecutionContext.ActingAs`. Such a scope cannot be evaluated for an approver or for the sweeper (no
  user in the context), so entities scoped only this way require an explicit approver scope or are refused at startup.
  Cascade counting still ignores filters (ADR 0003), because the database does.

### 3. Default and startup
- An entity without a declared scope is "all rows" — the current behaviour — and startup lists such entities in a warning, so
  the choice is visible. Hosts can make "no scope declared" an error (`RequireRowScope = true`).
- A scope is declared on the root of an inheritance hierarchy; one declared on a derived type is refused at startup, because a
  stub of the base type would write a derived row without it (final review 5, TPH). A root scope can test the type
  (`x => !(x is Truck) || ((Truck)x).Region == "ON"`); it applies to derived rows in writes, agent reads and approvals
  (tested on three providers, final review 6).

## Consequences
- One extra query per changed row of a scoped table for its before-image and one for its after-image, inside the run's
  transaction (per table with `WHERE key IN (...)` is v0.2).
- Row scope is the host's rule; Vetoable guarantees it is applied to every agent read, every proposed and applied write, and
  every approval.

## Implementation status (2026-12-08)

Done and tested on three providers: AddRowScope, inheritance through a navigation, AllRows, RequireRowScope; agent reads; `[RefersTo]`
arguments; update_fields checks the scope on the key before loading the row; before- and after-images of every changed row, rows the action detached or cleared from the tracker included (final review 3, M1b);
approvers (existing rows at approve, created rows at apply). `UseQueryFiltersAsRowScope` is v0.2.

## Amendment (2026-12-18): a row scope is for reading too
ABP trial 2: host staff, whose row scope stopped their approval, still listed and read a tenant's suggestion with its diff. The
rule was only in the approval. Now one place, `PeopleView.MaySeeAsync`, decides who sees a suggestion: its author, or someone who
may approve it **and** sees every row it changes (`ChangeSetService.SeesEveryRowAsync`). Lists, the card, the audit, the events
stream, questions, the review record and the Blazor component all ask it. A partial overlap is therefore not visible either: the
person could not approve it. The author keeps their suggestion, without the rows (before or after) they no longer see; an agent's
view of its own change hides them the same way (`IRowScopeCheck.CanSeeChangeAsync`, which fails closed: by default it asks `CanSeeRowAsync`). A row the change creates is tested before apply by running the scope in memory on the proposed values (its parents read by foreign key; what cannot be run is hidden) and after apply by its real key. The answer is computed once per suggestion per read (`ChangeSetService.HiddenRowsAsync`). A list cursor that would name a hidden suggestion is sealed with data protection. Written limits: docs/limits.md#row-scope-and-reading.

## Amendment (2026-12-19): rows of a many-to-many join table
No scope can be declared on a join table that has no class of its own, and "no scope" means every row is allowed. A change that
only adds a tag to tenant B's order holds the join row alone, so tenant A's staff saw the suggestion and could approve it. A join
row is now seen exactly when the row at each end of its foreign keys is (`CanSeeRowAsync` on both). An end the same change creates
is a row of the diff and is judged there. A key that cannot be read back, or that leads to no row of a scoped end, leaves the join
row hidden. Tested over HTTP (list, card, audit, approve) and through the service on three providers.

## Amendment (2026-12-19): one rule that every place asks, and a grid that asks it of every kind of row
Five reviews in a row found the same rule missing for one more kind of row or in one more place. The rule now has one home, and a test
asks it everywhere.

- **One function.** `ChangeSetService.MaySeeAsync` is the rule: the one who asked, or someone who may decide. "May decide" is
  `CannotDecideAsync`: the right to approve the suggestion, and every row it changes, deletes or creates inside the person's row scope.
  `PeopleView.MaySeeAsync` only forwards to it, so lists, the card, the audit of one suggestion, the events stream, questions, the review
  record's reasons, the Blazor component and `IVetoableVisibility` all ask the same code. Approve, reject, apply and take back ask the same
  `CannotDecideAsync`. Before, a rejection and a take-back made through the service asked only for the right (the HTTP endpoints already
  answered 404). A suggestion whose action is no longer installed is still rejected by the right alone ([extending](../extending.md)).
- **A re-pointed join row.** When a change moves a join row's foreign key from one row to another, the row it left and the row it goes to
  must both be seen: the change carries the key of the old one. Before, only the new end was asked.
- **Join rows in writes.** §2 "Writes" holds for a join row too: it is inside the author's scope, and at apply inside every approver's,
  exactly when the rows at both of its ends are (`RowScopeQueries.JoinRowInScope`). Before, a join table declared no scope, so a person or
  an assistant could propose a label on another tenant's order.
- **A created row whose scope reads a key the app chose** (a tenant in a composite key) is judged by that key: it is a proposed value like
  any other. Only a key the database makes cannot be run in memory. Before, such a row was hidden from everyone with a scope.
- **A real key that starts with "+"** (a phone number) names a row that exists: a change to it is found under its record
  (`RecordRef.IsNotARecordYet` is true only for a row the change creates).
- **The grid.** `tests/Vetoable.AspNetCore.Tests/VisibilityGrid` is one theory over the kinds of row a diff can hold (changed, created,
  deleted; join rows added, removed, of two tenants, with a payload, re-pointed; keys with "+", ",", "\" and a space; a child scoped through
  its parent; `AllRows`; no scope; an owned type; a stamped-only row; a mix) × the places a suggestion can be learned of or acted on (the
  list's views, cursors and filters; the card in every state; questions; the record's badge and history; the audit list, export and check;
  the live stream, resumed and caught up; the review record; assistants' runs and conversations; the package seam; approve, reject, apply,
  take back and withdraw over HTTP and through the service; proposing; an assistant's tools over MCP and its own conversation) × the viewers
  (a person of each tenant, an approver of every tenant, the author, an author whose scope moved, an auditor, an admin, a customer, an
  assistant for each tenant). The expectation is one function, `VisibilityGrid.Rule`. A hidden suggestion must get the answer of a made-up id,
  and nothing sent may hold its id, or a key, a value or a name of a row outside the viewer's scope. It runs on SQLite, PostgreSQL and SQL
  Server (`Vetoable.Matrix.Tests`).
- **Not decided** then, decided in the next amendment: a take-back of an original the viewer does not see, and `IVetoableVisibility`
  asked about an assistant.

## Amendment (2026-12-20): what the review of the grid decided
- **A button is the service's promise.** The card's Approve and Take back, and the names under "who may still approve", ask
  `ChangeSetService.MayDecideAsync`, the same rule the click meets (the right and every row). Before, Take back and the names went by the
  right alone, and the click answered 403. `PeopleView.ShowAsync` requires the service.
- **A take-back is seen with its original.** The rule runs over the rows of the take-back and of the suggestion it takes back, however
  deep. A take-back restores only some of the original's rows and names the original (`revertOf`), so someone who does not see the
  original does not see its take-back, even when every row the take-back itself changes is theirs.
- **A row an applied change deleted is judged by its "before" image**, in memory, from the values the change holds, the way a row a
  change will create is judged by its proposed values. It fails closed: no values kept, a value that cannot be read back, a parent that
  is gone. Before, an applied delete of a row of a scoped entity was outside every scope, so nobody could take it back.
- **`IVetoableVisibility` is about a person.** For an assistant, also one acting for a person who sees the suggestion, the answer is false.
- **A placeholder key is marked, not inferred.** `EntityChange.PlaceholderKey` is set by whoever builds the diff (true for the "+n" of a
  row the database will key, false once applied). Only a diff stored before the mark is read by its "+" (and then only for a created row).
- **A table without a class of its own** (a many-to-many join table, a property bag). All of them share one CLR type, so a scope for
  one is declared by its NAME: `AddRowScope("OrderTag", ...)`, `AllRows("Bag")`. A declaration on the shared type itself
  (`AddRowScope<Dictionary<string, object>>`) would be every join table's at once and is refused at startup.
  - With foreign keys (a join table): the rows at both ends, always; a scope declared for it by name is asked **as well**, never instead.
  - Without foreign keys: the scope declared for it by name is the rule. With none declared it has nothing to be judged by: in an app
    that declares any row scope it is hidden in reads and refused in writes, with a sentence that says what to declare; in an app that
    declares no row scope it is read and written like any other entity.
- **A delete, when a row is there under its key.** Usually that row is the one the delete is about (it still waits, and holds every
  value the change recorded): the database answers, whatever shape the scope has. When the row differs from what the change recorded
  (a later insert under the old key, or the row changed since), the deleted row is asked as well, in memory. The in-memory check has
  three answers - yes, no, cannot say - and only "yes" shows the suggestion: a row that cannot be judged (a shadow column, a database
  function, a value that cannot be read back) is hidden, for a row that is there as for one that is gone. So a new row under an old key
  never shows its tenant another tenant's delete.
- **Take back is offered only when it can be made.** What the built-in take-back refuses by the model alone - a row of a table without
  a class, a deleted row whose key the database makes, a deleted row with owned parts in tables of their own - is said by
  `IRevertPlanner.CannotTakeBack`, so the card shows the reason in words and no button. So an applied delete can be taken back only for
  rows the app keys itself.
- **The mark is evidence.** `PlaceholderKey` is part of the record digest (ADR 0029 §3) when the diff carries it; a diff stored before
  the mark keeps its digest. Every reader of "is this a new row" (`RecordRef.IsNotARecordYet`) goes by the mark.
- **`ChangeSetService.MaySeeAsync` and `IVetoableVisibility` agree**: both answer false for an assistant, also one acting for the author.
- A take-back chain is followed 32 levels (`ChangeSetService.MaxTakeBackDepth`), for the right and for the rows alike; a deeper one is
  refused in words when it is asked for.
- The grid has no skipped cell left. It gained the place "the card's buttons are what the service accepts" and an applied suggestion of
  the author whose scope moved (who holds the right to approve).
