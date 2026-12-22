# ADR 0027: Owned types are fields of their owner; shapes we cannot show do not stop the app

Status: accepted (2026-12-19), the owner's decision. v0.1. From the two compatibility trials (eShopOnWeb, and ABP and a Blazor Web App with Identity). The number is the next free one after [ADR 0026](0026-free-core-and-pro.md), which is on an unmerged branch; renumber if that changes.

## Problem

1. **A privacy gap.** On eShopOnWeb, `Order.ShipToAddress` is an owned `Address`. Vetoable named its rows `Address 4`, outside the semantic model, so `[Sensitive]` on `Address.Street` had no effect, `vetoable.json` could not name the field (`vetoable.json names entity 'Address', which the model does not have.`), `init` suggested nothing, and an approver saw a street and a zip code in clear. Complex types (matrix B5) had the same hole. Take-back refused an inserted owned row.
2. **A launch blocker.** Startup stopped with `IdentityPasskeyData (owned JSON)` on every .NET 10 app that uses ASP.NET Core Identity with the default template (schema version 3) and on ABP's Identity module. The message advised a value converter on a type that belongs to the framework.

## Decision

### 1. An owned type is part of its owner's row

A field of an owned type, or of a single-level complex type, is **a field of the root entity, addressed by its path**: `Order.ShipToAddress.Street` is the field `ShipToAddress.Street` of the entity `Order`. This is the name the diff already used for complex types (`Addr.Street`). It is the same name in:

- the semantic model (`SemanticField.Name`, described to agents like any field, with its `Sensitive` flag);
- `vetoable.json`: `"Order": { "fields": { "ShipToAddress.Street": { "sensitive": true } } }`;
- the attributes: `[Sensitive]`, `[AgentHidden]`, `[Describe]`, `[Money]`, `[AgentReadOnly]` on the property of the **owned class** apply to every path that class is used under (one `Address` under `ShipToAddress` and `BillingAddress`). The same fact said differently in an attribute and in `vetoable.json` stops startup, as everywhere (ADR 0011 §4).

Covered shapes: `OwnsOne` in the owner's table (table splitting), `OwnsOne(...).ToTable(...)` in a table of its own (one row per owner, key = the owner's key), optional owned types (`null` owned), owned types inside owned types (`A.B.C`), and single-level complex types.

### 2. The diff shows an owned row under its owner

An owned row never appears as an entity of its own. Its changed fields join the **owner's `EntityChange`** as `ShipToAddress.Street` (before, after), whatever the owner's change is:

- owner added: the owned fields are part of the added row;
- owner deleted: the owned fields read `value -> null`;
- owner modified, owned row changed, added (`Pickup: null -> new`) or removed (`Pickup -> null`): the owner's change carries the fields, and exists even if no column of the owner itself changed;
- the owned row's key is the owner's key and is not shown twice.

Because the name is the owner's, **every mask that applies to the owner's fields applies to these**, with no second code path: the card (`PersonFieldPolicy`: `CanReadAsync(owner)`, `CanReadSensitiveAsync(owner, "ShipToAddress.Street")`), `AgentView.DiffAsync` and `RowsAsync`, the value safety net (`EfSensitiveValues` reads owned sensitive values of the rows a change touches, so an address copied into a reason or an email text reads `***`), question and explain views, MCP tools, the review record's reasons, the audit feed and export. A row scope is the root's: an owned row is its owner's row (before- and after-image checks use the root type and key).

Agents read owned fields like any field: `query` and `get` return them, sensitive ones masked as `***`, and a sensitive owned field cannot be used to filter or sort (ADR 0004 §8). Owned fields are never `directEdit` (`vetoable.update_fields` changes an entity's own columns); saying so in `vetoable.json` stops startup.

### 3. The default is the one ordinary fields have

An ordinary field is visible and unmasked until someone marks it; `init` suggests marks from names. Owned fields behave the same: not marked, shown. `vetoable init` walks the owner's fields **by path** and applies the same name rules to the property's own name (`Street`, `ZipCode`, `Phone`, `Email`: sensitive; `Token`, `Password`: hidden). It also learned `zip` and `postcode`. A suggestion is written as `"ShipToAddress.Street"` under the owner.

This is a deliberate choice, not an oversight: an approver of a change needs to see what changes; masking by default would make every card unreadable. The privacy gap was that the marks **could not be set**; they can now, and the startup check says if a name in `vetoable.json` is not a field (`... a field of an owned or complex type is named by its path, like ShipToAddress.Street`).

### 4. Take back

The applied diff carries the path names, so take-back works for every owned case: a changed owned field is set back; an owned row that was added (all its fields started empty) is taken away; one that was removed is created again from the stored values; an inserted owner is deleted with its owned rows (each owned field must still hold what was written, the empty ones too); a deleted owner is inserted again with them. Rows recorded before this ADR as `Address 4` (a separate entity) are still refused: `... is owned by another entity; take it back by hand`.

The row a take-back needs is looked for with the app's query filters on; only a row they hide (soft delete) is then looked for **past** them, by the key of the original change's own diff. The author's row scope is applied when the run captures the change (ADR 0006), and rights are checked by the service as before. Written limit (docs/limits.md): a host that relies on an EF tenant filter **without** a Vetoable row scope can have a row of another tenant written by a take-back whose original named it. A row is created with a public or non-public parameterless constructor (domain entities often have a private one); an entity without one is refused with that reason, not with a reflection error.

### 5. Shapes that cannot be shown do not stop the app

Some shapes cannot be shown as fields of the owner: **a collection of owned rows (`OwnsMany`), an owned or complex type in a JSON column, a complex collection, a nested complex type, an owned type with a key of its own.** (An `OwnsMany` collection normally has a generated shadow key next to the owner's key: the matrix C5 refusal.) Until v0.2:

- **Startup does not stop.** It adds one line per shape to `/health` notes and the log: `Passkey.Data (owned JSON): Vetoable cannot show changes to this shape. An action that writes it is refused in the run (nothing is proposed); reading it is not affected.`
- **A write is refused in the dry run.** When an action's save contains a row of such a type, the proposal ends with `Actions may not write Passkey.Data (owned JSON): Vetoable cannot show changes to it, so nothing is proposed. Change it outside Vetoable, or map it as columns of its owner.` It is a message for people only (agents get the generic text), nothing is written, and the dry run is rolled back as always. So **nothing unseen is ever applied.**
- **Everything else on the entity works.** The shape's own fields are not in the semantic model and agents never read them; the entity's other columns are shown, proposed and taken back as usual (an action that renames `IdentityUserPasskey.Name` outside the JSON works; one that changes the JSON does not).
- **No extra line.** A default `dotnet new blazor --auth Individual` app and a default `dotnet new webapi` app with Identity start with `AddVetoable<T>()` alone. The trial's `v.RefuseWritesTo<T>()` (patch 0001) was a declaration the developer had to know to write for a table that belongs to a framework; this decision makes it the default for every such shape, so the declaration is not needed and is **not** added to the public API. A key or foreign key of a type Vetoable cannot show, and a key with generated and non-generated parts (C5), still stop startup as before.

An owned type in a JSON column is not exposed like the others: EF maps it as one column, and the diff would be one opaque value. Showing it as paths (`Data.Name`) is v0.2.

## Tests

- Matrix, on SQLite, PostgreSQL and SQL Server (`OwnedTypesOnEveryProvider`): insert, change, add and remove an optional owned row, a row in a table of its own, one type under two owners, an owner with a database-generated key (`+1`, then the real key), delete of the owner; each taken back; a stale owned field. The SQLite copy is kept in step.
- The privacy sweep (`OwnedSensitiveSweepTests`): a marker in an owned sensitive field; every list, card, history, audit, export, agent view, review-record and meta answer, for a person without the right and for the agent's own reads, is searched for it. A mutation check: remove `[Sensitive]` and the sweep fails.
- MCP tools (`OwnedToolTests`), `vetoable.json` paths and `init` (`OwnedFieldsJsonTests`).
- An Identity-shaped model (`UnshowableShapesTests`): the app starts with one line, names the shape, works for other actions, and refuses a write to the JSON column with nothing stored.
- Take back of a soft-deleted row and of an entity with a private constructor (`TakeBackDomainEntitiesTests`).

## Written limits

- **Upgrading an app that has owned types.** The model has more fields (`ShipToAddress.Street`), so its model hash changes. Nothing compares the stored model hash with the live one (ADR 0028 §8), and an action's signature does not contain the model, so no waiting suggestion goes out of date by that. A waiting suggestion that changes an owned row made **before** this version holds the old diff shape (`Address 4` as an entity of its own); the apply run now writes the row under its owner, so the fingerprints differ and it ends out of date once. Nothing is published, so it is stated, not migrated.

- `OwnsMany`, owned JSON, complex collections and nested complex types: not shown, writes refused (v0.2). Complex properties are one level deep.
- An owned row written outside Vetoable's reach (a database trigger) is as any other: the fact check counts rows.
- The values of an owned field in an `EfSensitiveValues` read are the current ones: an old street that was once there but is now neither in the diff nor on the row is not masked in free text.
