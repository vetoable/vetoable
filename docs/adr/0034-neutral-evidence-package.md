# ADR 0034: Vetoable.Evidence, the neutral evidence package for adapters on .NET Framework and EF6

Status: accepted (2026-12-23) as step 1 of the owner's order for old .NET and other languages (22.12.2026); its five open points
were settled by the owner's decisions of 2027-01-01 ([below](#the-owners-decisions-2027-01-01)). Additive: no public
behaviour changes, no schema change, no seam number raised ([ADR 0026](0026-free-core-and-pro.md) point 33). Amends the lists of
[ADR 0031](0031-packages-that-need-no-adapter.md): `Vetoable.Evidence` is neutral and sits below `Vetoable.Abstractions`.

## Context

An adapter that lives inside another application (EF6 on modern .NET, EF6 on .NET Framework 4.8, later other languages) does the
dry run and the apply there, and writes the apply record in the data's own transaction: the order of 22.12 settled this against
receipts. Such an adapter must compute the same fingerprint, the same audit hash and the same value text as the host, and write
the same rows into Vetoable's tables. The EF6 spike (19.12) did it by copying about 250 lines of the core, and could reuse only a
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
granted the internals by name when that adapter exists, at step 4 of the order ("propose and apply as steps"). A grant is intent,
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
  text that reads back (`0.3333333333333333`). The netstandard2.0 build works out the shortest digits with `BigInteger` (no
  runtime formatting or parsing; the nearest of the shortest, ties to even) and lays them out as .NET 10 does: plain from 10^-4
  to below 10^17 (10^9 for `float`), otherwise `d.dddE+XX`. The net10.0 build still calls `ToString("R")`.
- `DateOnly` and `TimeOnly` do not exist on .NET Framework; they are in the net10.0 build only.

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

Rules for the caller: every call takes the caller's connection and transaction and commits nothing. The suggestion's row is written
before the chain moves, so its row lock (a transition's compare-and-swap) is held before the head and the entry. `false` from
`TryUpdateAsync` means nothing was written: read again. Changing a suggestion's origin is refused, as in the EF Core store. The
writer's statements are plain ADO.NET: an EF6 adapter's command interception does not see them, so they need no announcing to
its guard, and a guard on the raw connection must let them through.

Not in the writer, on purpose: the apply claim of ADR 0032 (the host's runner holds it; the limit this leaves is point 5 of the
owner's decisions below), the store's own run-guard bookkeeping, and the startup health notes about keys
too long for the record index (the row is still written, as in the EF Core store).

## The owner's decisions (2027-01-01)

Five points this ADR left open, each accepted by the owner as proposed:

1. **The audit payload helpers stay internal.** `AuditPayload.Proposed`, `.Decision` and `.Applied` are not made public. An
   adapter's assembly is granted the internals of `Vetoable.Evidence` by name when that adapter exists (step 4 of the order).
   Nothing is granted now: there is no such assembly yet, and the list in `Vetoable.Evidence.csproj` is the one `Vetoable.Core` had.
2. **`System.Text.Json` 10.0.16 is the lower bound of the netstandard2.0 build** (§1). The net10.0 build has it in the box.
3. **`ChangeSetPageQuery` and `ChangeSetCursor` live in `Vetoable.Evidence`**, with type forwards from `Vetoable.Abstractions`
   (§2): the writer needs the instruction-index rule the first one holds.
4. **The names are accepted:** `EvidenceTableWriter`, `VetoableSqlDialect`, `DiffValueText`.
5. **The writer has no apply claim, and for the preview that is a limit, not a gap to close here.** In plain words: a suggestion
   that is applied through `EvidenceTableWriter` must be applied by one process only. The writer does not take the claim of
   [ADR 0032](0032-one-apply-runner.md) and does not look at one that the host's runner holds, so nothing in it makes two
   processes take turns. If two do apply the same suggestion at once, the compare-and-swap on its version lets one of them
   record Applied; the other gets `false` from `TryUpdateAsync` and must roll back its transaction, which takes its data change
   with it. What either of them did outside that transaction (a direct side effect) has happened. The host must therefore not
   run its own apply (auto-apply, the background apply, a person pressing Apply) for suggestions an adapter applies. The same
   limit is in the XML documentation of `EvidenceTableWriter` and in [Limits](../limits.md#approvals-and-apply).

## How it is kept

- `Vetoable.Evidence.Tests` runs against the netstandard2.0 build (a test fails if the reference ever resolves to net10.0): ADR
  0029's frozen vectors, the four fingerprints the EF6 spike printed on .NET 10 and .NET Framework 4.8 (`v2:1590…`, `v2:7abc…`,
  `v2:cbbb…`, `v2:e3f9…`), value texts with .NET 10's answers, 300 000 random doubles and floats against .NET 10's "R", every
  polyfill against the method it stands in for, and the writer on SQLite from the frozen schema file. On .NET 10 it loads the
  net10.0 build beside it in its own load context and compares both on random diffs, audit entries, values, suggestions and
  written rows, byte for byte. On Windows the project also targets net48, so CI's Windows job runs them on .NET Framework,
  all but the six that need .NET 10 to compare with.
- `EvidenceWriterOnEveryProvider` (SQLite in `Vetoable.EntityFrameworkCore.Tests`, all three databases in the matrix) sends the same
  writes through the EF Core store and through the writer into two fresh databases and compares every row of the six tables, then
  reads, lists and verifies the writer's rows with the host's store.
- `NeutralPackagesTests` and `.github/scripts/check-package-contents.py` have `Vetoable.Evidence` on the neutral list; the package
  may carry `lib/netstandard2.0` and `lib/net10.0`.

## Run on .NET Framework, and not verified

Run (2027-01-02): CI's `windows` job (windows-latest, a pull request) ran `Vetoable.Evidence.Tests` on .NET Framework 4.8:
82 tests, all passed, beside the 88 of the net10.0 target in the same job. The 82 are ADR 0029's frozen vectors, the four
fingerprints of the EF6 spike, the fixed value texts with .NET 10's answers (doubles, floats, and four decimals: `86.40m`, `100m`,
the smallest and the largest), the polyfills' fixed answers, and the writer's three tests on SQLite from the frozen schema file.
The first run there found one thing: under a test runner's shadow copy Microsoft.Data.Sqlite does not find its native library
on .NET Framework, so the test project turns shadow copying off.

Not run on .NET Framework, so still not verified there:

- The six tests that need .NET 10 to compare with: the 300 000 random doubles and floats against .NET 10's "R", and the
  comparison of the two builds on random diffs, audit entries, values (random decimals among them), suggestions and written
  rows. On .NET Framework the shortest-digits algorithm is proved on the fixed values only; it uses no runtime formatting.
- `decimal` beyond the four fixed values and the vectors: it keeps the shared expression `d / 1.000…m`. .NET Core's decimal
  division is a port of the same OLE Automation code, but that is read, not tried on .NET Framework across random values.
- The writer under System.Data.SqlClient (instead of Microsoft.Data.SqlClient) and under older versions of Npgsql, and
  Microsoft.Data.Sqlite on .NET Framework inside a host that shadow-copies its assemblies (ASP.NET on IIS does).
- `EvidenceWriterOnEveryProvider` (the writer's rows against the EF Core store's) runs on .NET 10 only.
