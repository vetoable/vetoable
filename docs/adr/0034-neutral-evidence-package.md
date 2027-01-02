# ADR 0034: Vetoable.Evidence, the neutral evidence package for adapters on .NET Framework and EF6

Status: accepted (2026-12-23) as step 1 of the project's plan of December 2026 for old .NET and other languages; its five open points
were settled by the owner's decisions of 2027-01-01 ([below](#the-owners-decisions-2027-01-01)). Additive: no public
behaviour changes, no schema change, no seam number raised ([ADR 0026](0026-free-core-and-pro.md) point 33). Amends the lists of
[ADR 0031](0031-packages-that-need-no-adapter.md): `Vetoable.Evidence` is neutral and sits below `Vetoable.Abstractions`.

## Context

An adapter that lives inside another application (EF6 on modern .NET, EF6 on .NET Framework 4.8, later other languages) does the
dry run and the apply there, and writes the apply record in the data's own transaction: that plan settled this against
receipts. Such an adapter must compute the same fingerprint, the same audit hash and the same value text as the host, and write
the same rows into Vetoable's tables. An EF6 spike (December 2026) did it by copying about 250 lines of the core, and could reuse only a
subset of `Vetoable.Abstractions` and `Vetoable.Core` for netstandard2.0: both projects hold interfaces with default
implementations (`IChangeSetStore`, `IVetoableAuthorizer`, `IDryRunner`, `IApplier`, ...), which the .NET Framework runtime cannot
load, plus static abstract members, `IReadOnlySet<T>` and `[GeneratedRegex]`.

## Decision

### 1. One more package, below Abstractions

`Vetoable.Evidence` targets netstandard2.0 and net10.0. `Vetoable.Abstractions` and `Vetoable.Core` reference it; an app gets it
through them and never names it. An adapter for .NET Framework references it alone. Graph (amends ADR 0031 §5):

```
Vetoable.Evidence            -> System.Text.Json 10.0.16 (netstandard2.0 only; in the box on net10.0)
Vetoable.Abstractions        -> Evidence
Vetoable.Core                -> Abstractions, Evidence, Microsoft.Extensions.DependencyInjection.Abstractions, ...Configuration.Abstractions
```

10.0.16 is the lowest System.Text.Json 10.0.x without a high-severity advisory (NU1903); it is the published lower bound in
`src/Directory.Packages.props`.

### 2. What is in it, and how it moved

Moved, file by file and unchanged, in the namespace `Vetoable`, with the visibility each had:

| From | Types |
|---|---|
| `Vetoable.Abstractions` | the diff model and the suggestion (`Model.cs`: `Diff`, `EntityChange`, `FieldChange`, `PlannedEffect`, `ChangeSet`, `Approval`, `Principal`, `ChangeSetOrigin`, `InstructionRef`, `ProposeOptions`, `AuditEntry`, `DataDifference`, `ActionCall` and the enums), `RecordKey`, `RecordRef`, `AuditDraft`, `ChangeSetEvent`, `ChangeSetCursor`, `ChangeSetPageQuery` (it holds the instruction-index rule the writer needs), `QuestionAudit`, `PackageAudit`, `AuditEvents` |
| `Vetoable.Core` | `DiffFingerprint`, `AuditChain`, `AuditElement`, `AuditProblem`, `VetoableException`; internal: `CanonicalText`, `AuditPayload`, `AuditFacts`, `ApprovalEvidence` |

`Vetoable.Abstractions` and `Vetoable.Core` keep a `[TypeForwardedTo]` for every public type that left them: a binary built against
0.1.0-preview.1 loads with the new assemblies (tried: a console app built against the old two assemblies printed the same
fingerprint and audit hash with the three new ones). `tests/PublicSurface` now lists the forwards (`forwarded-to ...`); the 33 type
blocks moved to `Vetoable.Evidence.txt` line for line.

The internal helpers stay internal (ADR 0031 §6: short names in an imported namespace; the formats are the contract, not the C#),
and `Vetoable.Evidence` grants its internals to exactly the assemblies `Vetoable.Core` granted. An adapter needs `AuditPayload.Proposed`, `.Decision` and `.Applied` to write
the payloads of ADR 0029 §5. **The owner's decision (2027-01-01, point 1 below):** they stay internal, and an adapter's assembly is
granted the internals by name when that adapter exists, at step 4 of the plan ("propose and apply as steps"). A grant is intent,
not a lock (ADR 0031 §6). No grant is written for an assembly that does not exist; until then the payload text is specified by
ADR 0029 and pinned by its vectors.

New public API (each line in `tests/PublicSurface/Vetoable.Evidence.txt`):

- `DiffValueText.Format(object?)`, `DiffValueText.IsSupported(Type)`: the value-to-text rule (§3), formerly the EF Core adapter's
  internal `DiffCapture.Format`, which now calls it.
- `EvidenceTableWriter`, `VetoableSqlDialect`: the write side of the tables (§4).

What stays out, and why:

- Every interface with a default implementation or a static member (`IChangeSetStore`, `IApplyClaims`, `IVetoableAuthorizer`,
  `IDryRunner`, `IApplier`, `IVetoableQuery`, ...): .NET Framework cannot load them. Their records stay beside them where they are
  not needed by an adapter (`AuditChainHead`, `StoredCopyProblem`, `SuggestionCounts`, which pages an `IChangeSetStore`).
- `AuditVerifier` (it reads an `IChangeSetStore`), `ChangeSetService`, the policies, the read side of the store, claims (ADR 0032),
  questions and the package tables: the host keeps them. An adapter verifies a single chain with `AuditChain.Verify`.
- Creating and upgrading the tables: only the host does it (ADR 0025). The writer checks the stamp and refuses any other version.

### 3. The value-to-text rule is one text on every runtime

Fingerprints are only comparable if two processes write the same value the same way. The closed set of ADR 0003 is unchanged.
Two differences of .NET Framework had to be closed in the netstandard2.0 build, where the runtime's own methods would not do:

- `double` and `float` "R": .NET Framework tries 15 digits, then 17 (1/3 is `0.33333333333333331`); .NET 10 writes the shortest
  text that reads back (`0.3333333333333333`). The netstandard2.0 build works the digits out with `BigInteger` (no runtime
  formatting or parsing). A text reads back as the value when it lies between the midpoints to the two neighbouring values;
  a midpoint itself reads back as the value only when the value's mantissa is even (round half to even), so `1E+23` is the
  text of the double below 10^23 and not of the one above. For 1 digit, then 2, and so on up to 17 (9 for `float`), two
  candidates are tried: the exact value cut off after that many digits, and that plus one in the last place. The first
  digit count with a candidate inside the interval wins; when both are inside, the nearer to the exact value, and the even
  one when they are equally near. Both must be tried: just above a power of two the gap below is half the gap above, and the
  nearer candidate can lie outside while the other is inside (2^-24 is `5.960464477539063E-08`; trying the nearer only gave
  `5.9604644775390625E-08`, one digit too many, for 46 doubles and 3 floats that are powers of two: found in review, fixed
  before any release). The digits are laid out as .NET 10 does: plain from 10^-4 to below 10^17 (10^9 for `float`),
  otherwise `d.dddE+XX`. The net10.0 build still calls `ToString("R")`. That the two agree is not proved but tested:
  .NET 10's texts for every power of two and the values beside it, for the pairs around a short midpoint and for the ends of
  the range are frozen in `tests/Vetoable.Evidence.Tests/Vectors/number-text.txt`, and random runs compare with .NET 10.
- `DateOnly` and `TimeOnly` do not exist on .NET Framework; they are in the net10.0 build only. **A limit:** the
  netstandard2.0 build is also what .NET 8 and .NET 9 load, where the two types do exist: there `DiffValueText.Format`
  refuses them (`VetoableException`) and `IsSupported` says no, while the host on .NET 10 writes them. An adapter on .NET 8 or
  9 maps such a column to `DateTime` or `TimeSpan`, or writes the text itself: `yyyy-MM-dd` and `HH:mm:ss.fffffff`.
- SHA-256 in the netstandard2.0 build is `SHA256.Create()`. **A limit:** on .NET Framework before 4.8 with the Windows FIPS
  policy on, that call throws (the managed implementation is not FIPS-validated); .NET Framework 4.8, the version the tests
  run on, does not. Not tried under FIPS.

The polyfills for the rest (`Convert.ToHexStringLower`, `SHA256.HashData`, `Enumerable.Order`, `string.StartsWith(char)`,
`string.Contains(char[, StringComparison])`, `Index`/`Range`, and the compiler's attributes) are internal and exist only in the
netstandard2.0 build.

### 4. The wire and storage contract adapters rely on

The texts that are hashed are ADR 0029's (fingerprint version 2, record digest, audit hash version 2, payloads), pinned by
`tests/Vetoable.Core.Tests/Vectors`. Value texts are §3. Keys are `RecordKey.Join` of the value texts. What an adapter writes:

| Table (schema `vetoable`; SQLite: bare name) | Row written by `EvidenceTableWriter` |
|---|---|
| `ChangeSets` | `Id`, `Version`, `Status` (name), `Json` (the suggestion, System.Text.Json, enums as names), and the copies `CreatedAtTicks`, `ExpiresAtTicks` (UTC ticks), `ApplyDueAtTicks` (null, or 0 / next attempt when Approved and apply requested; never a claim), `AuthorId`, `AuthorKind` (the subject), `AgentId` (the acting agent), `ActionName`, `IsTrial`. A transition is `UPDATE ... WHERE Id = @id AND Version = @expected`: one row or nothing. |
| `ChangeSetRecords` | `RecordRef.Of(changeSet)` at insert; at a transition that carries an applied diff, the ones not there yet. |
| `ChangeSetInstructions` | at insert: the indexable instructions of the origin, lower case, once each. |
| `AuditHeads` | counted in SQL before the entry (`UPDATE ... +1` under `UPDLOCK, SERIALIZABLE` on SQL Server, `INSERT ... ON CONFLICT DO UPDATE` elsewhere), `LastSeq` set after it. |
| `Audit` | `ChangeSetId`, `Event`, `ActorId`, `AtUtc`, `AtTicks`, `PayloadJson`, `HashVersion` = 2; `Seq` from the database; then `PrevHash` (the chain's previous entry, or 64 zeros) and `Hash` = `AuditChain.Hash`. |
| `Outbox` | per event: `Id` = `{changeSetId}:{version}`, `Kind` = `event`, `Description` = the CloudEvents type, the envelope, `Position` = version × 1 000 000; when a suggestion becomes Applied, per effect: `Id` = `{changeSetId:N}:{i}`, `Position` = version × 1 000 000 + 1 + i; `State` = `Pending`, `Attempts` = 0. |

Stored values as the EF Core providers store them: on SQLite a Guid is upper-case text and a time is text
(`yyyy-MM-dd HH:mm:ss.FFFFFFFzzz`); on PostgreSQL a time is `timestamptz` in UTC; on SQL Server `uniqueidentifier` and
`datetimeoffset`. The SQLite shape is written down in `schema/vetoable-tables.sqlite.sql` (generated from a database the host
created; `EvidenceSchemaFileTests` keeps it so); the PostgreSQL and SQL Server shapes are the EF Core model of
`VetoableModelBuilderExtensions`, and the matrix proves the writer against them.

Rules for the caller: every write takes the caller's connection and an open transaction of that connection, and commits
nothing; without a transaction, or with one that is finished or belongs to another connection, it is refused
(`ArgumentException`) before anything is written. So are arguments that do not belong together: an insert that is not version
1, a transition that is not exactly one version on from the expected one, an audit entry or an event of another suggestion.
Times are whole microseconds, as everywhere in Vetoable: `AuditDraft` rounds its own down, and the caller gives the
suggestion's times (created, decided) with no more, or the host's verify will say the stored time is not the entry's.
An entry's time is UTC (`AuditDraft.AtUtc`): the EF Core store on PostgreSQL refuses another offset, and the writer turns one
into UTC there (the hash is over the UTC time either way); on SQLite and SQL Server both keep the offset they are given. The suggestion's row is written
before the chain moves, so its row lock (a transition's compare-and-swap) is held before the head and the entry. `false` from
`TryUpdateAsync` means nothing was written: read again (on SQL Server the statement reports its own row count, so a host's
trigger without `SET NOCOUNT ON` cannot turn a written transition into a `false`). Changing a suggestion's origin is refused, as in the EF Core store. The
writer's statements are plain ADO.NET: an EF6 adapter's command interception does not see them, so they need no announcing to
its guard, and a guard on the raw connection must let them through.

Not in the writer, on purpose: the apply claim of ADR 0032 (the host's runner holds it; the limit this leaves is point 5 of the
owner's decisions below), the store's own run-guard bookkeeping, and the startup health notes about keys
too long for the record index (the row is still written, as in the EF Core store).

**The writer enforces no rule of the lifecycle.** It checks that its arguments belong together and nothing else: it does not
ask whether Pending may become Applied, whether the approvals are enough, whether the approver may approve, whether the
suggestion has expired or the fingerprint still matches. It writes what it is given. `ChangeSetService` enforces those rules
in the host, and its check before an apply does not run in an adapter. An adapter calls the writer only for a transition the
host approved, and checks that itself first (status Approved, the fingerprint of what it is about to apply).

**The due column is the host's schedule.** The writer fills `ApplyDueAtTicks` exactly as the host's store does, because the
host's verify compares that column with the suggestion: null, or, for an Approved suggestion with `ApplyRequested`, 0 or the
next attempt's time. That value is what the host's background apply looks for, so an adapter that writes such a suggestion
hands it to the host's sweeper if the host runs one. And every write of a new version replaces the column, a claim held by a
host runner included (in the host's store too a write of a new version ends the claim, ADR 0032). The writer cannot keep a
suggestion away from the host's sweeper without a column that says who applies it, which is a schema step: until then it is
configuration (point 5 below), and it is the first thing step 3 of the plan has to settle.

## The owner's decisions (2027-01-01)

Five points this ADR left open, each accepted by the owner as proposed:

1. **The audit payload helpers stay internal.** `AuditPayload.Proposed`, `.Decision` and `.Applied` are not made public. An
   adapter's assembly is granted the internals of `Vetoable.Evidence` by name when that adapter exists (step 4 of the plan).
   Nothing is granted now: there is no such assembly yet, and the list in `Vetoable.Evidence.csproj` is the one `Vetoable.Core` had.
2. **`System.Text.Json` 10.0.16 is the lower bound of the netstandard2.0 build** (§1). The net10.0 build has it in the box.
3. **`ChangeSetPageQuery` and `ChangeSetCursor` live in `Vetoable.Evidence`**, with type forwards from `Vetoable.Abstractions`
   (§2): the writer needs the instruction-index rule the first one holds.
4. **The names are accepted:** `EvidenceTableWriter`, `VetoableSqlDialect`, `DiffValueText`.
5. **The writer has no apply claim, and for the preview that is a limit, not a gap to close here.** In plain words: a suggestion
   that is applied through `EvidenceTableWriter` must be applied by one process only. The writer does not take the claim of
   [ADR 0032](0032-one-apply-runner.md) and does not look at one that the host's runner holds, so nothing in it makes two
   processes take turns. If two do apply the same suggestion at once, the compare-and-swap on its version lets one of them
   record Applied; the other gets `false` from `TryUpdateAsync` and must roll back its transaction. That takes its data change
   with it only when the data was changed in that same transaction; a change made in another transaction, and anything done
   outside one (a direct side effect), has happened. The host must therefore not run its own apply (auto-apply, the
   background apply, a person pressing Apply) for suggestions an adapter applies, and nothing in the writer or in the tables
   stops it: see "The due column is the host's schedule" in §4. The same limit is in the XML documentation of
   `EvidenceTableWriter` and in [Limits](../limits.md#approvals-and-apply).

## How it is kept

- `Vetoable.Evidence.Tests` runs against the netstandard2.0 build (a test fails if the reference ever resolves to net10.0): ADR
  0029's frozen vectors, the four fingerprints the EF6 spike printed on .NET 10 and .NET Framework 4.8 (`v2:1590…`, `v2:7abc…`,
  `v2:cbbb…`, `v2:e3f9…`), value texts with .NET 10's answers, .NET 10's frozen texts of about 20 000 numbers (`number-text.txt`:
  every power of two of double and float with the value below and above it, the pairs around a short midpoint, the ends of
  the range, and decimals at every scale with zero, negative zero and 2 000 random ones), random doubles and floats against
  .NET 10's "R" (300 000 over all bit patterns and typed values, 600 000 with few mantissa bits set), every
  polyfill against the method it stands in for, and the writer on SQLite from the frozen schema file. On .NET 10 it loads the
  net10.0 build beside it in its own load context and compares both on random diffs, audit entries, values, suggestions and
  written rows, byte for byte. On Windows the project also targets net48, so CI's `windows` job runs them on .NET Framework,
  all but those that need .NET 10 to compare with. That job runs on every pull request (while the repository is public)
  and on a manual run of the workflow; it does not run on a push to `main` or in the nightly run, so a change is checked
  on .NET Framework before it is merged and not again after.
- `EvidenceWriterOnEveryProvider` (SQLite in `Vetoable.EntityFrameworkCore.Tests`, all three databases in the matrix) sends the same
  writes through the EF Core store and through the writer into two fresh databases and compares every row of the six tables
  (also with times that have microseconds and offsets other than UTC), then reads, lists and verifies the writer's rows with
  the host's store. `WriterTriggerOnSqlServer` (the matrix, SQL Server) writes through a host trigger that adds to the row count.
- `NeutralPackagesTests` and `.github/scripts/check-package-contents.py` have `Vetoable.Evidence` on the neutral list; the package
  may carry `lib/netstandard2.0` and `lib/net10.0`.

## Run on .NET Framework, and not verified

Run (2027-01-02): CI's `windows` job (windows-latest, on the pull request) ran `Vetoable.Evidence.Tests` on .NET Framework 4.8:
85 tests, all passed, beside the 93 of the net10.0 target in the same job. The 85 are ADR 0029's frozen vectors, the four
fingerprints of the EF6 spike, the fixed value texts with .NET 10's answers, .NET 10's frozen texts of 20 233 numbers
(`number-text.txt`: doubles, floats and decimals, as listed above), the polyfills' fixed answers, and the writer's five tests
on SQLite from the frozen schema file (its rows, a lost race and a rollback, the refused arguments, the due column, the
schema stamp). Earlier runs there found two things: under a test runner's shadow copy Microsoft.Data.Sqlite does not find its
native library on .NET Framework, so the test project turns shadow copying off; and the frozen schema file must keep its
line endings on Windows.

Not run on .NET Framework, so still not verified there:

- The eight tests that need .NET 10 to compare with: the random doubles and floats against .NET 10's "R" (two tests), the
  check that the frozen file is what .NET 10 writes, and the comparison of the two builds on random diffs, audit entries,
  values, suggestions and written rows (five tests). On .NET Framework the digits of a double or a float are proved on the
  frozen numbers, not on random ones; the algorithm uses no runtime formatting, so it has no reason to differ there.
- `decimal` beyond the frozen ones (every scale with zero, negative zero, trailing zeros and all 96 bits, and 2 000 random
  values): it keeps the shared expression `d / 1.000…m`.
- The writer under System.Data.SqlClient (instead of Microsoft.Data.SqlClient) and under older versions of Npgsql, and
  Microsoft.Data.Sqlite on .NET Framework inside a host that shadow-copies its assemblies (ASP.NET on IIS does).
- `EvidenceWriterOnEveryProvider` and `WriterTriggerOnSqlServer` (the writer against the EF Core store, PostgreSQL and SQL
  Server) run on .NET 10 only.
- `SHA256.Create()` under the Windows FIPS policy, and .NET Framework versions before 4.8.
- Two processes that really apply one suggestion at the same time through the writer: the limit of point 5 is read from
  the code (a compare-and-swap on the version, no claim) and the lost race is tested one write after the other, not
  concurrently.
