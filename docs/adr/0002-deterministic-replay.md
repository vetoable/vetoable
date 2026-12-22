# ADR 0002: Deterministic replay and a complete diff

Status: accepted (2026-12-07). Supersedes the "fingerprint of a ChangeTracker snapshot" part of ADR 0001.

## Context

Apply re-runs the action and compares the fingerprint of the new diff with the approved one (R3). The sprint-1 retro found that
half of the confirmed bugs live in this one mechanism:

- values that differ on every run (time, client-generated Guid keys, foreign keys to new rows) make a correct change always Stale (B12, B13);
- some changes are invisible in the diff but happen at apply: bulk `ExecuteUpdate/ExecuteDelete`, raw SQL, database cascades (B16);
- some changes are invisible because of formatting: `byte[]`, primitive collections, natural keys of new rows (B14, B15);
- the fingerprint encoding is ambiguous (B17); effect payloads are dropped and not fingerprinted (B20).

Each is patchable on its own, and each patch risks breaking another case. The construction has two truths: "what was approved"
is recomputed from a by-product (the ChangeTracker) instead of being fixed. Per our rule, the third patch is replaced by a decision.

## Decision

1. **Value tape.** Actions take time and new ids from `IVetoableValues` (scoped). In dry-run it records every value it hands out,
   in order, into the diff (`Diff.Replay`, not fingerprinted). In apply it hands out the same values in the same order.
   Outside Vetoable it returns real values, so the same business code serves the UI. `IVetoableClock` stays Vetoable's own clock.
2. **Generated keys are named, not compared.** A new row whose key is generated (database or EF value generator) is shown as `+n`,
   and every foreign key pointing at it is shown as `+n` too. A key that is not generated (natural key) is a normal field and is
   part of the diff and the fingerprint.
3. **Canonical values.** One formatter per type: decimals without trailing zeros, `DateTime` without changing its kind,
   `byte[]` as `sha256:<hash> (<n> bytes)`, collections as JSON arrays. The fingerprint is SHA-256 of canonical JSON
   (no separators to collide), and includes effect payloads.
4. **Complete or refused.** While an action runs, every command outside `SaveChanges` that is not a query is recorded
   (EF diagnostics, no host configuration needed). Such an action is refused at dry-run ("bulk operations and raw SQL are not
   supported in actions") and rolled back at apply. Deleting a row with database-side cascades requires the dependents to be
   loaded, so the cascade is visible.
5. **What actually happened is kept.** The Applied ChangeSet stores the diff of the apply run with real keys (`AppliedDiff`),
   for undo (E8), events (E5b) and auditors.
6. **Storage hygiene.** Enums are stored as strings; audit time is truncated to microseconds so every database round-trips it.

## Consequences

- The approver sees real times and ids that will be written, and the same values are written.
- Code that calls `DateTime.UtcNow` or `Guid.NewGuid()` directly still goes Stale at apply. That is safe (nothing wrong is applied)
  and visible; the docs tell developers to use `IVetoableValues`.
- Not covered yet (later): changes made by `SaveChangesInterceptor`s (B18), side effects outside the database during dry-run (B19:
  HTTP, other connections, sequences). These need the dry-run guard (sprint 2) and are documented as limits, not promised.
