# ADR 0005: Lifecycle, retries and events

Status: accepted (2026-12-07, v2 check taken). Needed for readiness 9 before sprint 2 (agent loop, events). Closes B21, B26, B27, B28, B30.

## Problem

A ChangeSet can stop moving: a crash between Approved and Apply leaves it Approved forever (B26); a deadlock at apply makes it
Failed forever (B27); the loser of an apply race gets an error although the change is applied (B30); apply has no actor (B28);
events exist only as "outbox rows for Applied" in the EF store; an action that uses the outbox cannot be called from the app's
normal UI path (B21).

## Decision

### 1. Every transition is an event, written in the same write
- The core produces one `ChangeSetEvent` per transition: CloudEvents 1.0, `id = "{changeSetId}:{version}"`,
  `type = "vetoable.changeset.{proposed|approval_added|approved|applied|rejected|withdrawn|expired|stale|failed|reverted}"`,
  `subject = changeSetId`, `time` = the audit time, `data` = status, approvals, reason written for people, counts — **no field
  values**. A handler that needs the diff reads it through a view with its own principal (people: their rights; agents:
  AgentView). Agents get events through the `vetoable_changeset_status` tool (wait up to 30 s for a change), filtered by AgentView, only for
  ChangeSets whose author is the agent's subject.
- The store contract becomes `TryUpdateAsync(next, expectedVersion, audit, events)`: ChangeSet, audit and events commit
  together or not at all. Events go to the outbox table (`Kind = "event"`); effects of Applied stay effects.
- Delivery is at least once, ordered per ChangeSet by version (outbox position = version × 1 000 000, the event first, then at most
  10 000 effects; a change that plans more is refused - sprint 2, T4b.3): head-of-line per ChangeSet (a later event of the same
  ChangeSet is not dispatched while an earlier one is pending). Handlers get an idempotency key = event id.

### 2. Dispatcher
- `VetoableDispatcher` (hosted service) claims outbox rows with a lease (`ClaimedUntil`, CAS), calls the handler registered for
  the kind (`IVetoableEffectHandler`, `IVetoableEventHandler`), marks Done, or retries with backoff. After N attempts the row is
  `Poison` and a `vetoable.effect.poisoned` event is written with id `"{outboxRowId}:poisoned"` (not a ChangeSet version). Several instances may run: the lease is the lock.

### 3. Sweeper
- `VetoableSweeper` (hosted service, same lease idea per ChangeSet): Pending or Approved past TTL → Expired; Approved within TTL
  and not applied → apply **only if apply was requested or auto-apply is on** (the crash case, B26); a ChangeSet that waits for
  a person to press apply is left alone; transient apply failures → retried with backoff, attempts counted on the
  ChangeSet; after N attempts → Failed "gave up after N attempts" (with the last transient reason). Any exception of one
  ChangeSet (an app timeout included) is one attempt of that ChangeSet, never the batch's; both hosted loops end only on the
  host's stop token, never on an exception type (final review 3, W2, D6). The caller's own cancellation is not an attempt.

### 4. Failure classes (B27)
- Transient: the codes in ADR 0004 §4. The ChangeSet stays Approved; `Attempts + 1` and `NextAttemptAt` are a versioned
  transition with its own audit entry and event (`vetoable.changeset.apply_retry_scheduled`), so "one audit entry per version"
  holds.
- The write that records an attempt or a terminal state can itself meet a transient failure (a second deadlock). It is tried
  again up to four times with a short random wait; if it still cannot be written, nothing is written, the ChangeSet is as it
  was (Approved, appliable again) and the caller gets `VetoableTransientException` ("busy"), never the database's exception.
- Permanent: business rule (`BusinessRuleException`), Vetoable refusals, fingerprint mismatch (Stale), lost rights (Failed).

### 5. Apply has an actor (B28)
- `ApplyAsync(id, Principal by)`: a person who may approve may apply; auto-apply's actor is the last approver; the sweeper's
  actor is `vetoable:system`. The audit records the actor. (Made exact by [ADR 0029](0029-evidence-formats-version-2.md) §8:
  the same rights as approving, and the author only after others fully approved.)

### 6. The race loser gets the result, not an error (B30)
- On a CAS conflict at apply the service reloads; if the ChangeSet is Applied (or another terminal state), that state is
  returned. Only a conflict that leaves the ChangeSet movable is an error. Apply of a ChangeSet that is already Applied returns
  it (a second click, or a loser that arrives after the commit; sprint 2, E6).

### 7. The outbox works outside Vetoable too (B21)
- `IVetoableOutbox.Enqueue` in Normal mode (no run) adds an outbox row to the app's own DbContext (the scoped context the
  action's service uses; `modelBuilder.AddVetoable()` maps the table), saved by the app's SaveChanges in the app's
  transaction, dispatched the same way. The same business code serves the UI and agents.

### 8. One runner per apply (amendment, 2026-12-20)
- §3's "same lease idea per ChangeSet" was not built: two applies of one suggestion (the approving request and the sweeper,
  two requests, two instances) could both run the action's method, and only the version check of §6 kept the rows to one.
  [ADR 0032](0032-one-apply-runner.md) builds it: a claim with an end time on the suggestion's row, taken before the method
  runs. §6 stays as written for the caller - the one who comes late gets the result - but it now waits for the runner that has
  the claim instead of running the method and losing.

## Consequences
- Two hosted services; both safe to run on several instances.
- Event payloads are for people; agents get them through AgentView only.
- Effects and events share one table and one dispatcher.

## Implementation status (2026-12-08)

Done and tested on three providers: events in the same write; dispatcher with leases checked on every update, head-of-line by an
explicit position (event before its effects), due-only selection in SQL, poison once without a chain (events are not re-announced);
sweeper on due ChangeSets only; transient attempts as versioned transitions; apply actor; race loser; outbox in normal mode; the
agent status tool. Crash at every write leaves a consistent state after restart (matrix G3).
