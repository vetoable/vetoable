# ADR 0032: One runner applies a suggestion at a time

Status: accepted (2026-12-20). Amends [ADR 0005](0005-lifecycle-and-events.md) §3 and §6 and the "Not a promise" line of
[ADR 0018](0018-nothing-leaves-a-run.md). No schema change (the schema version stays 8).

## Problem

At apply the app's action method could run twice for one suggestion without anything having failed. With
`AddVetoableBackground`, the sweeper could start applying a just-approved suggestion while the request that approved it was
still applying it. Two people pressing Apply, a double click, or two instances of the app did the same. The rows were applied
once, because the last write of an apply compares the suggestion's version and the second one lost. But the method had run in
`Apply` mode in both, so whatever it did directly (the recipe's last resort: a line in a file, a job in a store of its own) had
happened twice. It was written down as a limit. It should not be one: nothing failed, and the app could do nothing about it.

ADR 0005 §3 said the sweeper works with "the same lease idea per ChangeSet" as the dispatcher. That was never built: the only
thing between two applies was the version check at the end.

## What says "this suggestion is being applied"

Before this ADR nothing did. These are all the places that start an apply, and what each of them could see:

| Who starts an apply | Where | What it checked before running the method |
|---|---|---|
| The request with the last approval (auto-apply) | `ChangeSetService.ApproveAsync` → `ApplyCoreAsync` | status Approved |
| A person pressing Apply | `ApplyAsync(id, person)` | rights, status Approved |
| The sweeper, for a requested apply that is due | `VetoableSweeper` → `ApplyAsync(id)` | status Approved, `ApplyRequested`, the next attempt's time |
| The same runner again, after it lost its own last write to a question | `RaceRetry` in `ApplyCoreAsync` (ADR 0023) | the same |
| A retry after a failure that passes | the sweeper, when `NextAttemptAtUtc` is due (ADR 0005 §4) | the same |
| The apply of a take back | the same paths: a take back is a suggestion of its own | the same |
| Another instance of the app | all of the above, in another process | the same, read from the database |

The one source of truth for "who is applying it" is now a claim in the store, on the suggestion's own row.

## The rule

**At most one runner executes the action's method for a suggestion at a time, across requests, the sweeper and instances. A
runner that comes late does not execute the method at all.** It does not count on losing the last write.

The method runs again for the same suggestion only after an attempt that did not finish: it failed for a passing reason and is
tried again, the caller gave up (a cancelled request), the process died, or the runner was still going when its claim ran out.

## Decision

### 1. The claim

- A runner takes the claim before it runs the method, in one compare-and-swap statement: "claim this row if it still has the
  version I read, is still Approved, and no claim on it has time left". The statement commits on its own, before the apply
  transaction begins, so every connection and every instance reads it.
- The claim has an end time: now plus `VetoableOptions.ApplyLease` (2 minutes by default, at most 30 minutes, at least
  1 second: with less the app does not start, because no claim would ever hold). A claim past
  its time is free for the next runner. That is what keeps a dead runner from holding a suggestion forever. A stored claim
  is believed for at most an hour from the reader's now (`IApplyClaims.LongestHeld`): one that ends later (a clock that
  jumped, a row edited by hand) is read as no claim.
- **Only the runner that holds the claim writes an attempt.** A write that keeps the suggestion Approved and moves its version
  (a scheduled retry) ends the claim on the row. So the sweeper's "this one threw, count an attempt" write
  (`RecordFailedAttemptAsync`) takes the claim first, and writes nothing while another runner holds it: written beside a
  runner that is inside the method, it would take that runner's claim away, make it lose its last write, and have the method
  run again at the retry. Writes that end the suggestion (expired, failed, out of date) need no claim: after them nothing
  runs the method again.
- The claim moves no version and writes no audit entry or event: "one audit entry per version" (ADR 0005 §4) holds, and the
  apply's own last write still compares the version it read, as before. That comparison stays as the second line of defence
  for the rows; it is no longer what keeps a second method run from starting.
- **The approval that is applied at once writes the claim in its own write.** With auto-apply, the write that makes the
  suggestion Approved also claims it. From the moment anyone can read "Approved", the approving request is the runner. The
  sweeper cannot get in between, so the apply's actor is the last approver, as ADR 0005 §5 says, every time.

### 2. Where it is kept: no new column

The claim lives in `ChangeSets.ApplyDueAtTicks`, the column the sweeper already selects by:

| Value | Meaning |
|---|---|
| null | nothing applies it on its own (not approved, or waiting for a person to press Apply) |
| 0 or more | the schedule: the sweeper applies it from that time (0: now; a time: the next attempt, ADR 0005 §4) |
| below 0 | a claim: a runner is applying it and holds it until minus this value |

Every write of a new version sets the column from the suggestion again (the schedule). So the write that ends an attempt -
Applied, a terminal state, a scheduled retry - ends its claim in the same statement, and a claim can never outlive the attempt
that took it by a version. A question about the suggestion (ADR 0023) writes the row without a new version and does not touch
the column.

A new column would have meant schema version 9, an upgrade step and its frozen snapshot two days before the first release, for
one nullable number. The sign carries it instead. No release has shipped, so no older library can misread the column.

### 3. What a late runner does

- **The sweeper** does not list a suggestion whose claim has time left. If it loses the claim between listing and claiming, it
  moves on and looks again next round.
- **Every other caller** (a person's approval or Apply, your own call of `ApplyAsync`) does not run the method. It waits for the runner that has the claim, looking
  every 50 ms for up to 10 seconds, and answers with what that runner left: the applied suggestion, or the state it ended in
  (ADR 0005 §6, "the race loser gets the result"). If the runner gave the claim back without finishing (a failure that
  passes), the waiting request takes the claim and applies, as a press on Apply during the wait between attempts always did.
  After 10 seconds it answers with the suggestion as it is, still approved, with a reason on that answer (code
  `being-applied`, never stored): "This is being applied right now, so nothing was started a second time. If it still says
  approved in about 2 minutes, press Apply again." While it waits it only reads the claim (`GetApplyHeldUntilAsync`), with
  a pause that grows from 50 to 400 ms; the checks of an apply (the audit log, the host's authorizer) are made again only
  when the claim is free. This is also what the public `ChangeSetService.ApplyAsync` does now: it can take up to 10 seconds
  longer than the apply itself.
- **A claim that cannot be read is a claim that is held.** If the store cannot answer the claim now (SQLite's one writer is
  busy with the runner that has it; a deadlock), the runner does not start. The built-in store reads the row before it
  writes, so a late runner does not wait for the writer's lock at all.

### 4. Giving the claim back

An attempt that ends without a write of its own gives the claim back at once: the caller cancelled, or an exception came
from outside the apply. A runner that lost its own last write to a question and tries again at once (ADR 0023) keeps its
claim from one try to the next: given back in between, the sweeper could take it and the request would wait for its own
apply. It keeps it only while it holds: if the claim's time ran out during the try that lost, another runner may have the
suggestion by now, so the next try starts with no claim and takes a fresh one or is told that someone has it. That includes the claim an
approval wrote when nothing was started with it (the first read after the approval failed, or the request was cancelled
there). The release is one statement
that only matches the runner's own claim. If it cannot be written (the database is away), the claim ends at its time.

### 5. Retries are unchanged

A failure that passes is still one attempt: `Attempts + 1`, `NextAttemptAtUtc`, an `ApplyRetryScheduled` entry, and Failed
after `MaxApplyAttempts` (ADR 0005 §4). That write ends the claim, so the next attempt is due when the schedule says, not when
the claim would have run out.

## What happens when something breaks

| What happens | State afterwards | Does the method run again? |
|---|---|---|
| The sweeper looks while a request is applying | the claim has time left: not listed | no |
| Two people press Apply, or one twice | one takes the claim; the others wait and get its result | no |
| Another instance looks or is asked to apply | it reads the claim from the database | no |
| The process dies before the claim is written | Approved, no claim; the sweeper applies a requested apply on its next round | it had not run |
| The process dies after the claim, before or inside the method | the transaction is gone, the row is Approved with a claim; nothing runs until the claim's time; then the sweeper applies a requested apply | yes, once more (it may have run before the crash) |
| The process dies after the method, before the commit | the same: the database rolled the transaction back | yes, once more |
| The process dies after the commit | Applied; the claim went with that write | no |
| The method is still running when the claim's time is up | another runner may take the claim and run; the rows are applied once (the version check) | yes |
| The attempt fails for a passing reason (deadlock, timeout) | a scheduled retry, as before | yes, at the retry |
| The runner loses its own last write to a question (ADR 0023) | tried again at once, up to 4 times, as before | yes |
| The app's execution strategy retries the run (`EnableRetryOnFailure`) | as before, inside the one attempt | yes |
| The caller cancels the request during the apply | claim given back; a requested apply is done by the sweeper | yes |
| The suggestion ends out of date, failed or expired | terminal; the method ran in that attempt and its rows were rolled back | no |
| The release cannot be written | the claim ends at its time | not before then |
| A person presses Apply (auto-apply off) and the process dies | the claim runs out; the suggestion waits for a person again, as before. A press before that waits 10 s and says "being applied right now ... press Apply again in about N" | when someone presses again |
| The sweeper's own check of a suggestion throws while another runner is inside the method | nothing is written: the attempt is the claim holder's to write | no |
| A question is asked while a runner is inside the method | the claim is untouched (a question moves no version); on PostgreSQL and SQL Server the apply can lose its last write and runs again at once, under the same claim | yes there, as before |
| The suggestion expires while a runner is inside the method | Expired; the runner loses its last write and its rows are rolled back | no |
| The store wraps the built-in one and does not pass `IApplyClaims` through | no claims: as before this ADR, and said at startup and on the settings page | it can, from the ordinary race |

So a direct side effect at apply is **at least once after a failure, exactly once without one**. The planned effects of the
outbox are unaffected: they are written with the rows and delivered after the commit (ADR 0005 §1-§2).

## Per database

- **PostgreSQL** (apply in REPEATABLE READ) and **SQL Server** (SNAPSHOT or SERIALIZABLE): the claim is a single `UPDATE ...
  WHERE` under the default isolation of a statement on its own. Two claimers take the row's lock in turn and the second finds
  the condition false. The claim commits before the apply transaction takes its snapshot, so it never makes the apply's own
  last write a serialization failure. A late runner writes nothing, so it cannot cause one either.
- **SQLite**: one writer at a time. A claim made while another apply's transaction is open waits for it, then finds the
  suggestion applied and does nothing.
- **The memory store** keeps the claim under its one lock.

### 6. The store's contract, and a store that does not keep it

`IApplyClaims` is an optional interface of the store, like `IAuditChainHeads`: `TryClaimApplyAsync` (the compare-and-swap),
`TryUpdateAndClaimApplyAsync` (the approval's write with the claim in it), `ReleaseApplyAsync` (one's own claim only) and
`GetApplyHeldUntilAsync` (for the one who waits). `ApplyClaimsContractTests` is the contract, run on the memory store and on
the EF store on three databases. A store of your own gives the promise when it implements the interface; without it the apply
works as before this ADR.

The interface is found on the registered store object, so a store that wraps the built-in one and does not pass it through
turns the promise off. That must not be silent: with background work on, Vetoable warns at startup (the log, `/health`), and
the settings page has the line "One runner applies a suggestion at a time: Yes / No" ([extending](../extending.md)).

The sweeper's list is the same in both built-in stores: a claim that holds is not listed; a claim that no longer holds is put
back to the schedule when the sweeper meets it, so a suggestion that waits for a person (a crash in the middle of a person's
apply) is not listed again every round.

## Tests

`ApplyClaimsContractTests` (the memory store and EF on three databases, and the SQLite copy): the store's contract of §6 -
one claim for eight runners, held until its time, released only by its owner, ended by every write of a new version, written
with the approval, not the sweeper's on a suggestion that waits for a person, believed for an hour at most.

`OneApplyRunnerOnEveryProvider` (matrix, and its SQLite copy): the sweeper's real loop every 5 ms against an approving request
whose method takes 300 ms - the method runs once, the apply's actor is the approver; a second instance sweeping and a person
pressing Apply there while the first instance is inside the method; eight parallel presses; a crash at every write of the
flow, with the method not run while the dead runner's claim has time left and the suggestion applied once it has run out; a
runner slower than its claim (the written limit); a cancelled apply gives the claim back; a failed attempt is retried on its
schedule; the sweeper's own failure writes no attempt beside a runner that is inside the method; a person's apply that died
says when to press again and is left to people; a question asked, and a time to live that ends, while a runner is inside the
method; a store that keeps no claims still applies and is named at startup.

`ApplyClaimTests` (core, memory store): the same rule without a database, the wait and its end, the approval's claim given
back when the step after it fails, a claim the store cannot answer read as held.

Mutation: with the claim taken out of the apply and of the approval, the overlap tests fail on all three databases; with the
claim taken out of the sweeper's attempt write, its test fails.

## Written limits

- A direct side effect at apply can still happen more than once after an attempt that did not finish (the table above). Use
  the outbox for anything that must not repeat ([recipe](../recipes/side-effects.md)).
- After a crash in the middle of an apply the suggestion waits for the claim's time (2 minutes by default) before it is applied
  again. Before this ADR the sweeper picked it up on its next round, and could do so while the first runner was still alive.
- An action slower than `ApplyLease` can be run by a second runner. Set `ApplyLease` above your slowest action.
- The claim's time is compared with each instance's own clock, like the outbox lease: instances whose clocks differ by more
  than the lease can overlap.
- A request that waits for another runner answers after at most 10 seconds with "still approved" and the reason; the events
  stream says when it is applied.
- If the app's execution strategy sends the claim a second time after a commit whose answer was lost, the runner reads its
  own claim as someone else's and waits for it to run out. Two runners can ask for the same end time, so the stored value
  cannot say whose it is; a column for the owner is a schema step. The mistake is on the safe side.
