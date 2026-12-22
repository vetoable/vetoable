# ADR 0001: ChangeSet core ("pull request for data")

- Status: Accepted (2026-12-05)

## Context
LLM agents (and humans) need to change business data inside a company's own application. Every change must be reviewed, approved by humans, applied exactly as approved, audited and reversible.

## Decision
- A `ChangeSet` is the only path to apply a change. States: Pending, Approved, Applied, Rejected, Withdrawn, Expired, Stale, Failed, Reverted.
- Single writer: `ChangeSetService`. Every transition is a compare-and-swap on `Version`.
- Propose = dry-run of the action through the app's own business logic; the diff is fingerprinted.
- Apply = run the action again inside one DB transaction; commit only if the new fingerprint equals the approved one; domain changes, the Applied transition, audit and outbox commit together. Otherwise Stale.
- Approvals: humans only; the author never approves own ChangeSet; agents have no approve tool.
- ChangeSet stores the action signature hash; a changed signature makes Apply refuse (Stale).
- Audit is append-only with a hash chain per ChangeSet (no global contention); approver identity comes from the app's SSO; all times are UTC.
- ChangeSets live in the application database (schema `vetoable`) in v0.1 so Apply is atomic.
- Side effects only through the Vetoable outbox. Not enforced yet: a direct `HttpClient` call or another connection inside an action runs for real during dry-run (planned: dry-run guard, sprint 2). Bulk operations and raw SQL through EF are refused (ADR 0002).

## Invariants (must be executable checks in tests)
R1 approvals complete before apply · R2 no self/agent approval · R3 applied == approved (fingerprint) · R4 one transaction for apply · R5 CAS on every transition · R6 dry-run leaves no trace · R7 append-only audit in the same transaction · R8 permissions re-checked at apply · R9 signature hash checked at apply · R10 an agent acts with the rights of the person it acts for and its own profile, never more than either.

## Consequences
Non-deterministic business logic produces Stale; actions take time and new ids from `IVetoableValues`, which replays dry-run values at apply (ADR 0002). Generated keys are named `+n` in the diff. The core has no dependency on EF Core; adapters implement `IDryRunner` and `IApplier`.
