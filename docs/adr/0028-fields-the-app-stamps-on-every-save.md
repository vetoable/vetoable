# ADR 0028: Fields the app stamps on every save

Status: accepted (2026-12-19), the owner's decision. v0.1. From the two compatibility trials (the Clean Architecture template, eShopOnWeb, ABP). It supersedes the parts of [ADR 0021](0021-values-that-differ-every-run.md) §1 that say "an updated field is never volatile" and "a business date is a business value", for fields that are **declared**; the rest of ADR 0021 (the value tape, `volatile` for event-log tables) stands. The number follows [ADR 0027](0027-owned-types-and-shapes-we-cannot-show.md); [ADR 0026](0026-free-core-and-pro.md) is on an unmerged branch.

## Problem

Vetoable applies a change exactly as approved: it runs the action again at apply and compares the apply run's diff with the approved one. Almost every real app writes values that differ between two runs, on every save:

- a `SaveChanges` interceptor or a base class sets `LastModified`, `LastModifiedBy`, `UpdatedAt` (the Clean Architecture template, ABP's `LastModificationTime`, `LastModifierId`, `CreationTime`, `CreatorId`, `DeletionTime`, `DeleterId`);
- a framework sets a concurrency token to a new value (`ConcurrencyStamp` of Identity and ABP, a version Guid);
- a constructor takes the clock (`Order.OrderDate = DateTimeOffset.Now`, eShopOnWeb).

The dry run and the apply write different values, so every such change ended **Stale**. The trial's workaround (take the time from `IVetoableValues` and the user from `VetoableExecutionContext.ActingAs` in an interceptor) needs the app's code changed, and cannot reach a framework's own interceptor or a constructor.

## Options

1. **Make them agree**: Vetoable supplies the values through the value tape (ADR 0002, ADR 0021), so the dry run and the apply write the same. This is what `IVetoableValues.UtcNow()` already does for code that asks for it.
2. **Leave them out of the comparison**, for declared fields, and check what they hold.

## Decision: declare, leave out, and check; agree where the app's code lets it

**Agreement is the safer design, and it stays the recipe for code the app owns** (§5). It cannot be the mechanism: Vetoable would have to overwrite what the app or its framework wrote after their own code ran, and that fails in three ways. (a) *Ordering*: an app's interceptor may run after any interceptor of Vetoable's; a value written later wins and the change is Stale again, silently. (b) *Format*: Vetoable knows a time, but not whether `LastModifiedBy` holds an id, an email or a display name, nor what makes a version token. (c) *A constructor's value* is read by the entity's own logic (a due date from `OrderDate`) before any save. So the mechanism is exclusion, with a check that makes exclusion safe.

### 1. Declaring

A field is stamped only when someone says so, in one of two places (the same fact said differently in both stops startup, as everywhere):

- `[Stamped(StampKind.Time | Person | Token)]` on the property;
- `"stamped": "time" | "person" | "token"` on the field in `vetoable.json`, by its path for a field of an owned type (`"ShipToAddress.UpdatedAt"`, [ADR 0027](0027-owned-types-and-shapes-we-cannot-show.md)).

The kind says what the field may hold: `time` (a date or time of the change), `person` (a person of the change), `token` (a **concurrency token**: only a property EF Core knows as one, `IsConcurrencyToken`, whatever its type: a Guid, bytes, a number or a string).

Startup refuses, with the field named: a **key**, a **foreign key**, a **money** field, a **direct-edit** field, a kind that does not fit the type (a `time` that is a string), an unknown kind, a name that is not a field, and a `token` that is **not** an EF concurrency token (a stock count, a status stored as a number, a points balance or a tenant id declared `token` would otherwise be writable unapproved; a declaration of that kind stops startup with the field named). A field that a **row scope reads** also stops startup: the scope would be decided on a value nobody approved. An approver must see those. Everything else, including a `[Sensitive]` or hidden field, may be declared; the other rules still apply to it.

Nothing is auto-detected. A name that looks like an audit column is **never** treated as stamped on its own: a field Vetoable guessed at would be a hole. `vetoable init` only **suggests** (§4).

### 2. What the card and the fingerprint show

For a stamped field, on an inserted row and on an updated row, the diff the approver sees and the fingerprint read **`(set when applied)`** (ADR 0021's placeholder), never a value. The applied diff, the audit and take-back keep the real values the apply wrote.

Whether a stamped value *changed* depends on the run: a user saving twice writes the same name, an approver does not. So that the approved diff and the apply run agree about which fields are in the diff at all:

- a row that changes (Modified) shows every stamped field that changed, and **every stamped `person` field of its entity**, written or not (a time or a token is new on every run, a name is not);
- a row whose only changes are stamped fields stays in the proposal, **never dropped** (§3): both sides read `(set when applied)`, and a stamp from **empty to set, or from set to empty**, reads `empty -> (set when applied)` or the reverse (§9). The fingerprint carries every one of them;
- an inserted row shows the stamped fields it wrote with a value.

### 3. The safety rule: what may differ, and what is checked

Only these may differ between the approved diff and the apply run:

1. **only fields declared stamped**; every other field of the row, its key, its kind (added, modified, deleted) and every other row are compared exactly as before;
2. **on every row the run writes, and every such row is in the approved diff** (R3). A row whose only changes are stamped fields (an aggregate's code that stamps a child or a parent) is in the proposal with `(set when applied)` on both sides of the fields that change, in the fingerprint, and in the stored applied diff (and the record history) with the real values; the audit entries list no rows. The dry run and the apply run the same code, so the two agree; a test checks the fingerprint (`StampedFieldsOnEveryProvider`). **The card** folds such rows (`stampedOnly: true` in the card answer: only stamped fields, none going from empty to set or back) into one line per entity type, "3 more Order records only get their last-edited time or person updated", a button with `aria-expanded` that opens the rows; nothing is hidden, only folded. **What a host must not declare stamped**: a field that carries state (`ExpiresAt`, `LockedUntil`, `PublishedAt`, an assignee): its value is not compared. Even then the row is in the approval and on the card, and its time or person is checked by kind; only the new value is not shown. An earlier version dropped such rows from the proposal; that changed the fingerprint of suggestions made before. Nothing was published, so nothing migrates;
3. **only values of the declared kind**, checked at the end of **every** dry run and apply, before anything is stored. A violation refuses the run (a message for people only; an agent gets the generic text; nothing is written):
   - `time`: empty, unchanged, within ten minutes of the clock when the run ends, or one of the times `IVetoableValues.UtcNow()` recorded in the dry run and replayed (the tape; an apply days after the proposal still writes the proposal's time). A time with an offset is the instant it is. A time **without** one (a local `DateTime.Now` read back from a column that keeps no offset) is read both ways, as UTC and in the app's own zone: either may be near the clock; anything else is refused;
   - `person`: empty, unchanged, or the id or name of a person of this change: its author (the person who asked, never the agent), an approver who approved it, the person who applied it, or Vetoable's own `vetoable:system`;
   - `token`: empty, unchanged, a Guid, a whole number, or bytes in the form Vetoable writes them (`sha256:<64 hex> (n bytes)`).

So a stamped field cannot carry a value an approver would care about: a time two days away, a name that is not part of the change, or text. A field that is sensitive or approval-relevant becomes stamped only by an explicit declaration, and never if it is a key, foreign key, money or direct edit. A row that someone else changed meanwhile is still Stale through every field that is not stamped: the old value of a stamped field is not compared (its before reads `(set when applied)` too), so a concurrency token no longer makes a change Stale by itself.

`Stale` still names the first difference outside the stamped fields.

**The card's "out of date"** ([ADR 0016](0016-data-for-the-windows.md) §5) follows the same rule, so it says what the apply will find: a stamped field that reads `(set when applied)` is not compared with the row's value now and never gets a "now" value, so a row someone else saved meanwhile is out of date only through a field that is not stamped. A stamp that was empty and is set now is a difference, as it is for the apply; so is one the suggestion clears that is empty already. What is a stamp is what the app's model declares now: a field the model knows as an ordinary one is compared as a value even when its text is `(set when applied)` (a title that really reads so; a field whose declaration was taken out after the suggestion was made, which the apply ends Stale); the text alone decides only for a field the model does not list (a hidden one). One case the card cannot judge and leaves to the apply: a stamp shown as `(set when applied)` on both sides that someone emptied meanwhile.

### 4. `vetoable init`

Writes `stamped` suggestions with a source, next to the existing rules, never over a person's entry:

- **time**: `Created`, `CreatedAt`, `CreatedOn`, `CreationTime`, `LastModified`, `LastModifiedAt`, `LastModificationTime`, `Modified`, `ModifiedAt`, `Updated`, `UpdatedAt`, `DeletionTime`, `DeletedAt` (date/time fields, any case);
- **person**: `CreatedBy`, `CreatorId`, `LastModifiedBy`, `LastModifierId`, `ModifiedBy`, `UpdatedBy`, `DeletedBy`, `DeleterId`;
- **token**: a property EF knows as a **concurrency token** that the database does not generate (`ConcurrencyStamp`, a Guid version). A `rowversion` the database makes is already "(set by the database)" and is not compared.

Personal data outranks it (`CreatedByEmail` is sensitive, not stamped). The same rules cover ABP's audit columns and Identity's `ConcurrencyStamp`, on inserted rows as on updated ones; a test says so (`StampedColumnsTests`).

### 5. Who is acting

`VetoableExecutionContext.ActingAs` (existing): the person the change is made for, while a dry run or an apply runs; the same in both, the author (`.Subject` for the person behind an agent), **never the approver**; null outside a run. It is the one public way. The trial asked for `ActingAs` on `IVetoableValues` and an earlier draft of this ADR added it; it is **not** added: a second way to read the same thing, and a principal on an interface for time and Guids. Code that takes the time from `IVetoableValues.UtcNow()` and the person from `ActingAs` agrees with itself and needs no declaration; a declared field is checked all the same.

The person who applies is also passed to the run as one of its people (§3), so an interceptor that stamps the HTTP user at apply writes a user that the check accepts.

### 6. Take back

A take-back's own run writes the stamped fields again through the app's code. So it does not compare them with what the original wrote and does not set them back; the one exception: a stamp the original wrote on a row that had none (the before was empty) is cleared again.

### 7. The startup message

The advice for apps with `SaveChanges` interceptors now names the declaration first (`[Stamped(StampKind.Time)]`, `"stamped": "time"`, `vetoable init`), then the recipe (`IVetoableValues.UtcNow()`, `VetoableExecutionContext.ActingAs`).

### 8. A declaration is part of what was approved

A stamped field is not compared, so the declaration itself is what an approval rests on. It is checked **per suggestion, on the entities that suggestion touches**. Since every row an apply writes is in the approved diff (§3), the entities in the diff are exactly those whose declarations matter:

- the diff carries `Declared`: for each entity type in it that declares stamped fields, `Entity.Field:kind` strings in canonical order;
- the fingerprint's text has them as a **last section** `"d":[…]` ([ADR 0029](0029-evidence-formats-version-2.md) §3), **only when there are any**. An entity that declares nothing contributes nothing, not an empty marker: a diff of undeclared entities has byte for byte the fingerprint it had before declarations existed, and the version prefix (`v2:`) is unchanged. Version 1 fingerprints never knew the section and are compared as they were;
- at apply, the apply run's diff carries the declarations as they are now. A suggestion approved under one declaration of an entity and applied under another is **out of date**, with the reason "the app's declaration of fields set when applied changed for `<entity>`" (the stale difference has kind `declaration`). A suggestion that does not touch that entity is unaffected, and so is **every suggestion after a library upgrade**: the declarations are not part of an action's signature (an earlier draft put a digest of all of them there, which made every waiting suggestion of an app that adds its first declaration, or of a library upgrade, look like "the code changed"; it is gone);
- verify (`/audit/verify`) recomputes the fingerprint from the stored diff, `Declared` included, and the audit's record digest covers it: a stored diff whose declarations were edited is seen.

The declaration is also in the **semantic model** (`SemanticField.Stamped`, so in the model hash); a model with no stamped field hashes exactly as before (a known-answer test). The model hash is the audit's: it is recorded at Proposed and read back by verify against the stored copy; nothing compares it with the live model at apply, so a changed model never makes a suggestion stale by itself.

### 9. A deletion is not a stamp

Where "deleted" means a timestamp is set (`DeletedAt`, `DeletedOn`, `DeletionTime`, with `DeletedBy`/`DeleterId`), marking and un-marking a row is a change an approver must see: "merge customers" would otherwise show A's change and hide B's deletion. So:

- **A change of a stamped field between empty and set is a change** (§2): the row is in the proposal, before empty, after `(set when applied)` (or the reverse for a restore), and the card never folds it (§3). The fingerprint carries it, so the dry run and the apply agree. Since §3 never drops a row, a stamp that stays set no longer hides a row either; the fold is the card's.
- **`init` does not suggest a deletion column as stamped unless the entity has a separate deleted flag** (a bool named `IsDeleted`, `Deleted`, `IsSoftDeleted`). Without a flag the timestamp IS the deletion and stays an ordinary, visible, approved field. With a flag, the flag stays ordinary and the time and the person may be stamped: the row shows because the flag changes. A person may still declare such a column stamped by hand; §2 then keeps the deletion visible.
- **Startup refuses a stamped field that a global query filter reads**, and **stops when it cannot check**: the filters are found through the EF Core API at run time, and when this EF has neither known member and any stamped field is declared, the app does not start (the message names the EF version): a check that cannot be made is not a check that passed. A host that has no stamped field is not asked (the soft-delete filter), with the field named: the row's existence would change on a value nobody approved. Like a row scope that reads one (§8).

## Tests

- The trial's case, on SQLite, PostgreSQL and SQL Server (`StampedFieldsOnEveryProvider`, SQLite copy kept in step): an interceptor that stamps time, user and a version, dry run as one person and apply as another, Stale before and applied after; a constructor that takes the clock; a concurrency token; a user that is the same in one run and not in the other; a field that is **not** stamped changed between approval and apply, still Stale and nothing applied; a smuggled value (a time two days away, a name outside the change), refused with nothing stored; `ActingAs` is the author; take back.
- Declaration rules, the checks by kind, `init`'s suggestions (including ABP's audit columns and `ConcurrencyStamp`) and `ActingAs` (`StampedColumnsTests`); a token that is no concurrency token, a row scope that reads a stamped field, a declaration in the model hash, the fingerprint of a diff, and a changed declaration making a pending suggestion that touches its entity stale (and not one that does not), a local clock in two zones, and bytes (`StampedSafetyTests`); a soft delete and a restore through a stamped time, and a deleted flag with a stamped time, on three providers (`StampedFieldsOnEveryProvider`); `init` and the query filter (`StampedColumnsTests`).

## Written limits

- The old value of a stamped field is not compared; a person who edits only a stamped field behind an approval's back is not noticed.
- A stamped time must be near the clock (in UTC or in the app's zone), or one the tape recorded: a time the app computes from something else (a due date) is not a stamp; declare nothing, or take it from `IVetoableValues`.
- A person the app writes in another form (an email when the interceptor was told an id) fails the check; say so in the app, or declare nothing and use `ActingAs`.
- A card shows a stamped field as `(set when applied)` on updated rows too; it does not say whether the value will change.
