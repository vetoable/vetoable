# ADR 0029: Evidence formats, version 2 (fingerprint, audit chain, approvals)

Status: accepted (2026-12-19), the owner's decision. Spec first: this ADR, then the code. It amends [ADR 0001](0001-changeset-core.md) (R1, R2, R3, R7, R8), [ADR 0005](0005-lifecycle-and-events.md) §5 (who may apply), [ADR 0016](0016-data-for-the-windows.md) §4 (verify) and [ADR 0026](0026-free-core-and-pro.md) point 4 (the origin in the `Proposed` entry). The number follows 0027 and 0028, which are on an unmerged branch.

## Context

Writing the open specification of the format showed that the two things a reader is asked to trust were not pinned:

- the **fingerprint** ("applied == approved") was whatever `System.Text.Json` wrote by default, had no version and no known answer;
- the **audit chain** joined its fields with an unescaped `|`, hashed payloads whose key casing differed from entry to entry, and `/audit/verify` never looked at the suggestion itself: an edited diff, status or approval still read "intact";
- an **approval** did not say what was approved; the development switch for self-approval worked anywhere and left no mark; rights were re-read before the apply transaction, not inside it.

Once the library is published, chains written by it make these formats permanent. Nothing is published yet, and the only data is in development databases.

## Decision

### 1. Every format carries its version; nothing is rewritten

| Format | Version 1 (until now) | Version 2 (this ADR) | Where the version is |
|---|---|---|---|
| Diff fingerprint | 64 hex digits | `v2:` and 64 hex digits | the prefix of the string |
| Audit entry hash | `prev\|seq\|…` joined with `\|` | a canonical array (§4) | `Audit.HashVersion`, `AuditEntry.HashVersion` |
| Audit payload | mixed casing, serializer order | camelCase, fixed order (§5) | the entry's hash version |
| Approval | who, decision, time, reason | and the fingerprint approved, and the development mark | the fingerprint's own prefix |

- New entries and new fingerprints are **always version 2**. The library has no way to write version 1.
- **Old data is never rewritten** ([ADR 0025](0025-vetoable-upgrades-its-own-tables.md) §1). The verifier knows both versions: an entry is checked by the rule of the version it states.
- A suggestion that waits with a version 1 fingerprint is still applied: the apply run's diff is fingerprinted with the version of the stored fingerprint and compared. Its later entries are version 2 (a mixed chain).
- In one chain the version never goes down: a version 1 entry after a version 2 entry is a problem (`version-went-back`). So the weaker rule cannot be used for a new entry of a chain that already has a version 2 entry. An unknown version is a problem (`unknown-version`); an entry that states the wrong version does not recompute (`entry-changed`).
- A version 3 would add a row to this table and a rule to the verifier; the prefix and the column make that unambiguous.

**Schema step 6 to 7**: `Audit.HashVersion` (integer, not null, default 1), so every entry already there is version 1, and the table `AuditHeads` (§9), filled by counting the entries there. Additive, in one transaction, with a frozen snapshot of version 6 and rows written by the version 1 library (§10).

### 2. Canonical text

Version 2 hashes the UTF-8 bytes of a **canonical text**, written by Vetoable's own writer (`CanonicalText`), never by a serializer's defaults:

- JSON with no white space; object members in the order this ADR gives, never sorted or reordered by a library;
- the values are strings, `null`, `true`, `false`, and whole numbers in decimal with no sign for zero or more, no exponent and no leading zero (a count, a version). There are no fractions: every value of a diff is already text (DM-5 of the specification);
- a string is written between `"` with exactly these escapes: `\"`, `\\`, `\b`, `\t`, `\n`, `\f`, `\r`, any other character below U+0020 as `\u00xx` with lower-case hex, and a surrogate that is not half of a pair as `\udxxx` with lower-case hex. Every other character is written as itself (UTF-8), including `/`, `<`, `>`, `&`, `'`, `+`, U+007F, U+2028 and everything above U+007F;
- **no Unicode normalisation**: text is hashed as the code points it has. `é` (U+00E9) and `e` + U+0301 are different values, as they are in the database;
- ordering, where a list is ordered, compares UTF-16 code units (ordinal), as version 1 did.

This is RFC 8785's string rule; the object rule is stricter (a fixed order, no sorting), and numbers are whole.

### 3. Fingerprint, version 2

`"v2:" + hex(SHA-256(text))`, where the text is

`{"alg":"vetoable-diff-2","c":[C,…],"x":[X,…]}`

- `C` = `{"e":entity,"k":key,"t":kind,"f":[F,…]}`, ordered by entity, then key; `F` = `[field,before,after,ref]` ordered by field; `kind` is `Added`, `Modified` or `Deleted`;
- `X` = `[kind,description,payloadJson]`, ordered by kind, description, payloadJson; `payloadJson` is hashed as its text, never parsed;
- `D` (only when the diff has any, [ADR 0028](0028-fields-the-app-stamps-on-every-save.md) §8): a last member `"d":[string,…]` after `"x"`, the stamped declarations of the entities in the diff as `Entity.Field:kind`, ordered ordinally. Without declarations the text has no `"d"`, exactly as before. The record digest carries it too. Known answers: `DeclaredFingerprintTests`, and the sixth vector of `evidence-v2-vectors.json` (`reference-v2.py` computes it). The diff of the apply run carries the same list, so the applied diff's record digest covers it as well.

What it covers is what version 1 covered: every changed row with its values before and after, and every planned effect. It does not cover `displayName` and `replay` (they can differ between two runs without the change differing).

**Values that are not real values.** A value shown as `(set when applied)` (a volatile or stamped field, [ADR 0021](0021-values-that-differ-every-run.md), ADR 0028), `(set by the database)` or `***` is in the diff as that text and is hashed as that text. The fingerprint does not know about them: what a capture writes for a field is the capture's rule, the fingerprint's version says only how a diff becomes a hash. So ADR 0028 needs no new fingerprint version; a change in what the capture writes makes waiting suggestions out of date at apply, as before.

**Dates and numbers in values** are text in the capture's canonical form before they reach the fingerprint; the fingerprint does not reformat them.

**The record digest.** `DiffFingerprint.RecordOf(diff)` is `"v2:" + hex(SHA-256(…))` of the same text with `"alg":"vetoable-diff-record-2"`, each `C` carrying `"n":displayName` after `"t"`, and a last member `"r":[replay…]` in stored order. It is for evidence only (§6): it lets a verifier see that the stored diff, including the names people read, is the one that was proposed, and that the stored applied diff is the one that was applied.

**Known answers.** In `tests/Vetoable.Core.Tests/Vectors/`: `spec-v0-test-vectors.json` is the specification's own file, unchanged (four version 1 fingerprints, three version 1 audit hashes); `evidence-v2-vectors.json` holds the version 2 answers for the same four diffs and a fifth (non-ASCII, quotes, `&`, `<`, `>`, `+`, an apostrophe, a grave accent, a backslash, control characters, U+007F, U+2028, a character outside the BMP, the two forms of `é`), each with its canonical text and record digest, and a version 2 chain of four entries. A lone surrogate, which a JSON file cannot hold, is pinned in the test itself. The version 2 answers were computed by `reference-v2.py`, a separate script written from this ADR's words (about sixty lines), then compared with the library.

### 4. Audit entry hash, version 2

`hex(SHA-256(text))`, where the text is the canonical array of eight strings

`["vetoable-audit-2",prevHash,seq,changeSetId,event,actor,atUtc,payloadJson]`

- `seq` in decimal; `changeSetId` in the lower-case 8-4-4-4-12 form; `atUtc` as `yyyy-MM-ddTHH:mm:ss.ffffffZ` in UTC, always six fractional digits (the entry's time is whole microseconds); `payloadJson` as its stored text.

Every field is a quoted, escaped string, so no value of one field can be read as the end of it: the `|` collision of version 1 (`actor = "a|b"`) is not possible. Genesis and the per-suggestion chain are unchanged.

### 5. Audit payloads, version 2

Written by `AuditPayload` through the canonical writer: camelCase keys, in this order, every key always present unless marked optional.

| Event | Payload |
|---|---|
| `Proposed` | `actionName`, `signatureHash`, `argumentsHash`, `fingerprint`, `record`, `requiredApprovals` (number), `expiresAtUtc`, `modelHash`, `revertOf`, `initiator`, and `origin` only when there is one: `{isTrial, instructions:[{source,id,version}], runId, trigger, causedBy}` |
| `ApprovalAdded`, `Approved`, `Rejected` | `reason`, `fingerprint`, `selfApprovalInDevelopment` |
| `Applied` | `fingerprint`, `appliedRecord` |
| `Withdrawn` | `{}` |
| `Expired`, `Stale`, `Failed` | `reason`; a `Failed` of an apply refused by §9 also has `elements`, the parts that differed |
| `ApplyRetryScheduled` | `attempts` (number), `reason` |
| `RevertProposed`, `Reverted`, `Reinstated` | `by` |
| `Asked`, `Answered` | `questionId` |

`argumentsHash` is the SHA-256 of the UTF-8 text of the action's arguments; the arguments themselves stay out of the log (AU-6). `expiresAtUtc` uses the format of §4. A package's own entries carry the package's payload as text; Vetoable does not shape it.

Readers of payloads (the History sentence, the audit feed) read the key in either casing, so version 1 entries still read.

### 6. An approval says what it approves

`Approval` gains `Fingerprint` (the suggestion's fingerprint when the person decided, with its version) and `SelfApprovalInDevelopment`. Both are in the decision's audit entry, so they are covered by its hash. A rejection carries them too. Nothing new is shown for the fingerprint: it is evidence, not a feature.

The decision's time is now one value: the approval's `AtUtc` and the entry's `AtUtc` are the same whole-microsecond time (finding 10).

**At apply**, before the run and again inside the apply transaction (§8), an approval **counts** only if all of these hold:

- its decision is `Approve` and its approver has not been counted already;
- its fingerprint equals the fingerprint being applied. An approval with no fingerprint (written before this ADR) counts only for a suggestion whose fingerprint is version 1; so deleting the fingerprint from an approval of a version 2 suggestion makes it not count;
- it is not the author's own, unless it carries the development mark and the switch is still on (§7).

An `Approve` that does not count because of its fingerprint ends the suggestion as **Failed** ("The approval of … was given for a different change than this one, so nothing was applied. Verify the audit log.", code `approval-mismatch`), whatever let its status reach Approved. Fewer counted approvals than required is refused as before (R1).

### 7. Self-approval only in Development, and marked

`VetoableOptions.AllowSelfApprovalInDevelopment` works only when the environment is `Development`:

- **the host's own environment decides**: where there is an `IHostEnvironment`, `AddVetoable` takes its name, whatever the options say. `VetoableOptions.EnvironmentName` is only for a process with no host (a console tool, a test); without it the environment is `DOTNET_ENVIRONMENT`, then `ASPNETCORE_ENVIRONMENT`, then `Production` (the host's own rule). So configuration alone cannot switch self-approval on in a deployed app;
- with the switch on anywhere else, `ChangeSetService` cannot be constructed and the app **stops at startup** (a hosted check) with: "AllowSelfApprovalInDevelopment is on, but this is the '…' environment. The author may approve their own suggestion only in Development; switch it off.";
- every decision the author makes on their own suggestion through the switch is marked: `Approval.SelfApprovalInDevelopment`, the audit payload, `decisions[].selfApprovalInDevelopment` over HTTP, and the card says "self-approval in development" beside it.

### 8. Rights at apply: inside the transaction, and who may press Apply

**Inside the transaction.** The re-check of R8 (the author may still propose the action; every approver may still approve the suggestion, as before) runs twice: before the run, for a fast refusal, and again inside the apply transaction, after the action has run and before the suggestion and its `Applied` entry are written. A right lost in between rolls the transaction back and ends the suggestion as Failed with the same reason as before. The second check also repeats §6.

Two things follow from where the second check runs. The host's authorizer is asked **with the run's own marker put aside, and nothing else** (an internal hook that Vetoable's own registration sets; it is no public type, it is not in the app's container, and it refuses while the action itself is still running, so an action cannot use it to step out of its run): its work (a directory lookup, its own database connection) is not the action's, so the rule that nothing leaves a run ([ADR 0018](0018-nothing-leaves-a-run.md)) does not stop it, and everything the host keeps on the flow (the HTTP context, a tenant, the culture) is there as in any other call. Vetoable's own reads for the check stay on the apply's connection. And the authorizer is now called **while the apply transaction is open**: one that reads, through its own connection, rows the same action is changing waits for the apply on a database that locks readers. That is a written limit. The host's authorizer answers from wherever it keeps rights; Vetoable cannot put that read under the database's lock, but there is no longer a window in which Vetoable writes after its last check.

**Who may press Apply.** ADR 0005 §5 says "a person who may approve may apply" and is silent about the author and about reading. ADR 0001's R2 forbids self-**approval**; applying a change that others have fully approved is a different act: nothing is decided by it. The rule, stated here because the ADRs did not:

- a person acting directly, with the right to approve this suggestion, who may read every entity it changes and sees every row (the same three checks as approve);
- **the author may apply only what others fully approved**: the approvals that count must reach `requiredApprovals`, and the author's own never counts (§6). With the development switch on, the author's marked approval counts (§7). A suggestion that still waits is refused by its status, as for anyone;
- Vetoable itself (the sweeper, auto-apply on the last approval) applies as before.

`ChangeSetService.CannotApplyAsync` answers this for the card's `canApply`, so the button and the refusal agree.

### 9. Verify ties the suggestion to its chain

`AuditVerifier` first checks the chain as before, by each entry's version (§1). If the chain is intact and complete, it then checks the **stored suggestion** against what the chain says, and names what differs: `AuditProblem.Code = "suggestion-changed"`, `Element` one of the names below, `Seq` the entry that disagrees, `Text` a sentence.

| Element | What is compared | v1 chain | v2 chain |
|---|---|---|---|
| `diff` | the fingerprint recomputed from the stored diff (by the version of the recorded one) equals the `Proposed` entry's; the record digest too | fingerprint | fingerprint and digest |
| `fingerprint` | the stored `fingerprint` equals the `Proposed` entry's, and every decision and `Applied` entry names the same one | Proposed, Applied | Proposed, decisions, Applied |
| `status` | the stored status is the one the chain's events lead to | yes | yes |
| `approvals` | the stored decisions are the chain's, in order: who, decision, reason; in v2 also the fingerprint, the development mark and the time | who, decision, reason | all |
| `appliedDiff` | present exactly when the chain has `Applied`; its record digest equals the entry's | presence | presence and digest |
| `origin` | the stored origin equals the `Proposed` entry's (none when the entry has none) | yes | yes |
| `requiredApprovals` | equals the `Proposed` entry's | yes | yes |
| `action` | name; in v2 also the signature hash and the arguments hash | name | all |
| `author` | the `Proposed` entry's actor | yes | yes |
| `expiry`, `revertOf`, `createdAt`, `initiator`, `modelHash` | equal the `Proposed` entry's (`createdAt` is its time) | `modelHash` | all |
| `storedCopy` | the copies a store keeps beside the suggestion (EF: the columns `Status`, `Version`, `AuthorId`, `AuthorKind`, `AgentId`, `ActionName`, `IsTrial`, the three times, and the record index) say what the stored suggestion says | yes | yes |

The status a chain leads to: `Proposed`, `ApprovalAdded` → Pending; `Approved`, `ApplyRetryScheduled` → Approved; `Applied`, `Reinstated` → Applied; `Rejected`, `Withdrawn`, `Expired`, `Stale`, `Failed`, `Reverted` → the same name; `RevertProposed` and entries that move no version leave it as it was. An event the library does not know is reported as `unknown-event`, and nothing else about that suggestion is judged: a later version wrote it, and this one cannot know what it changed.

The whole-log verify does the same for every suggestion, in the same single pass. It keeps a few short strings per chain (about half a kilobyte) until it has read that chain's suggestion; a very large log needs that much memory for the length of the request, and that is a written limit. A snapshot does not compare a suggestion whose chain goes on past the snapshot's end.

**Chain heads.** A chain's versions are counted against its suggestion, but entries that move no version (a question, a package's own entries) and a chain with no suggestion at all (a package's own subject) had nothing to be counted against. Every append now also moves the chain's **head** in the same write: `AuditHeads(ChainId, Entries, LastSeq)` (`IAuditChainHeads`; the memory store keeps the same). A verify reports `entries-missing` for a chain that ends before its head, or that is gone while its head is there.

**Apply believes the chain, not the row.** The comparison of this section, for the one suggestion, runs in apply: before the run, and again inside the apply transaction on the row as that transaction reads it, before anything of Vetoable's is written. A suggestion that is not what its chain describes (or whose chain is broken or short) is not applied: it ends as **Failed**, "The stored suggestion is not the one its audit log describes (…), so nothing was applied. Verify the audit log." (code `record-mismatch`), and the Failed entry names the elements. **A newer version's entry is not tampering.** When the only problems are an event or a hash version this build does not know (`unknown-event`, `unknown-version`), a later version of Vetoable wrote them and the app was rolled back. Apply then refuses to act and **changes nothing**: no Failed, no attempt counted, no entry written (`WrittenByNewerVersionException`: "Suggestion … was written by a newer version of Vetoable, or it was edited; nothing was changed."); the sweeper leaves it alone too, and remembers it for as long as the process lives (by its version), so it is not read and verified again every round. The suggestion stays as it is for a version that knows it. This is what lets a later version add an event without the earlier one destroying suggestions that carry it.

**The head is counted by the database.** The head's count is incremented in SQL (never read and written back), before the entry is written, and the head's row stays locked to the end of the transaction. Two appends to one chain therefore take turns even when their caller locked nothing (a package's own subject): the count is right and the chain does not fork. The count is the store's one raw statement. Inside a run, where raw SQL is refused, the guard lets through exactly the text the store announces while it sends it and nothing else: raw SQL of the app, or of an interceptor that runs while the store saves, is refused as ever. A package's action may append its own entry from inside its run (dry run and apply): what the action has pending is saved and shown first, and the entry and its head are the store's rows, not rows of the change. An append with no transaction of the caller's opens one, so the head is never committed without its entry.

So a row edited after approval, even one that agrees with itself (arguments, diff, fingerprint and approvals rewritten together), is stopped, not applied and found afterwards.

Not compared, because neither the chain nor a head says them: `statusReason` beyond what an entry's payload holds, `attempts`, `nextAttemptAtUtc`, `applyRequested` (it only asks for what the approvals already allow), `moved`; the text of questions and answers; outbox rows before delivery; the built-in agent's run records. A head removed together with its chain's last entries is not seen either. All are named in [limits](../limits.md).

### 10. Old chains, and how the upgrade is tested

The upgrade tests no longer make their old rows with the current library (it can no longer write version 1). `tests/…/Frozen/rows-schema6.json` holds the rows that the library at schema 6 really wrote (`UpgradeRig`'s suggestions: applied, rejected, pending with one approval, a question): version 1 fingerprints, version 1 hashes, old payload casing, approvals without a fingerprint. The rig loads them into the frozen tables of versions 4, 5 and 6 and starts the current library on them, with its clock set to the day they were written. After the upgrade: every hashed field is byte for byte the same, every version 1 chain verifies, the suggestions match their chains (§9), and a pending version 1 suggestion collects two approvals and applies, leaving a mixed chain that verifies.

### 11. The HTTP name `origin`

`ChangeSet.Origin` (stored, hashed in `Proposed`) keeps its name. The card's `origin`, a summary of the agent's work behind a suggestion, becomes **`agentWork`** (schema `AgentWork`; `AgentRunSummary` is already the item of the runs list). OpenAPI, the client types, the elements, the sandbox mock and the shipped bundle follow. The card part `origin` (a CSS part name) becomes `agent-work`, and the message keys `origin.*` become `agentWork.*`.

## Public API changes

- `DiffFingerprint`: `Current`, `Compute(diff)` now returns version 2, `Compute(diff, version)`, `VersionOf`, `Matches`, `RecordOf`, `Canonical`.
- `AuditChain`: `Current`, `Hash(version, prev, seq, draft)`, `HashedText`, `Check`; `Hash(prev, seq, draft)` is the current version; `Verify` stays the chain-only check (`AuditVerifier` is the full one). `AuditEntry.HashVersion` (default 1). A custom `IChangeSetStore` must store it and write `AuditChain.Current`; a store that forgets fails every verify, loudly.
- `Approval.Fingerprint`, `Approval.SelfApprovalInDevelopment`; `VetoableOptions.EnvironmentName` (hostless processes only); `ChangeSetService.CannotApplyAsync`; `AuditVerifier.VerifyAsync`; `AuditProblem.Element` (`AuditElement`) and three new codes; `StatusReasons.NotWhatTheLogSays` (code `record-mismatch`) and `ApprovedAnotherChange` (`approval-mismatch`); `AuditPayload`, `CanonicalText`, `ApprovalEvidence`.
- Optional interfaces: `IAuditChainHeads` and `IStoredCopies` for a store (read-only questions; they open no way around a run's guards). A custom store without them is verified as far as its chains and suggestions go.
- `WrittenByNewerVersionException`, `AuditProblem.UnknownEvent`.
- HTTP: `origin` → `agentWork`; `decisions[].selfApprovalInDevelopment`; `AuditEntryView.hashVersion`; `AuditProblem.element`.

## Consequences

- A reader can recompute a fingerprint and a chain from this ADR alone, in any language; the vectors say whether they got it right.
- `/audit/verify` now answers "is this suggestion the one the log describes", not only "is the log a chain".
- Version 1 stays verifiable (the owner's decision): mixed chains from development data keep verifying, and nothing is rewritten, as ADR 0025 promises.

## Written limits

- Someone who can write to the database can still rewrite a suggestion **and** recompute its whole chain; only an anchor outside the database sees that (out of scope here; recommended next, see the PR).
- What the end of §9 lists is not tied to the chain; `docs/limits.md` names each.
- Version 1 entries keep the `|` weakness; §1's "never goes down" rule limits it to chains that have no version 2 entry yet.
- An approval cannot be taken back once the suggestion is Approved (out of scope; see the PR).
