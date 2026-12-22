# ADR 0021: Values that differ every run

Status: accepted (2026-12-14). v0.1. From the eShop trial (ADR 0019). Amended by [ADR 0028](0028-fields-the-app-stamps-on-every-save.md): a field the app stamps on every save may be **declared** (`stamped`), on updated rows too; the rules below still hold for `volatile`.

## Problem
eShop's outbox recipe: the action joins Vetoable's transaction and writes an `IntegrationEventLogEntry` row; publishing is a
Vetoable outbox effect after commit. The row carries values that are new on every run - the event's `Guid.NewGuid()`
`EventId`, `CreationTime = UtcNow`, the EF transaction id, and the same Id and date inside its JSON `Content`. The dry run
and the apply run write different values, the fingerprints differ, and every such change ends Stale.

## Decision
1. **Per-run values are treated like values the database generates.** The diff shows them as `(set when applied)` and the
   fingerprint uses that placeholder; the applied diff (for the audit and take-back) holds the real values. Strict limits:
   - only on rows the change **inserts** - an updated field is never volatile;
   - only values that mean nothing to people. Declared `"volatile": true` is refused at startup on a key, a foreign key or a
     column behind a navigation. In the app's event-log and outbox tables (ADR 0019 §6) it may be a Guid, a date/time or a
     string named `...TransactionId`; on any other table only a Guid that is neither key nor foreign key (a business date
     is a business value). Anything else stops startup. The built-in presets (below) are event-log tables;
   - a JSON payload column stays fingerprinted; only the paths named in `"volatileJson": ["$.Id", "$.CreationDate"]` are
     replaced; a volatile Guid of the row is replaced wherever it appears in that row (its payload included);
   - a key made only of volatile columns is shown like a generated key (`+1`) and gets its real value at apply.
   Built-in presets: eShop `IntegrationEventLogEntry` (`EventId`, `CreationTime`, `TransactionId`; `Content` paths
   `$.Id`, `$.CreationDate`; event type from `EventTypeName`) and MassTransit `OutboxMessage` (`MessageId`, `SentTime`,
   `EnqueueTime`; event type from `MessageType`). A business value in the payload (a price) still makes the change Stale
   when it differs.
2. **Event-log rows read as one line.** A row the change inserts into an event-log or outbox table with a known event type
   reads `Will notify: ProductPriceChanged` (`notice` on the changed row; namespace and `IntegrationEvent` suffix dropped).
   Its payload is offered behind a disclosure (`payload`), through the value safety net (ADR 0016 §14). The wire keeps the
   raw fields; a person's card (full and compact) draws the row as that one line only, and its raw fields and payload under
   the card's technical More details (rehearsal 2, 15.12.2026: raw outbox rows read as noise to a decider).
3. **Effects that nobody delivers are said.** When effect handlers are registered but background delivery
   (`AddVetoableBackground`) is not, startup warns and `VetoableHealth` is degraded, and an applied change with effects
   says `deliveryNote`: "Effects will not be sent: background delivery is off."
4. **Stale says what moved.** A change that goes stale at apply keeps the first difference as data on the change (entity,
   key, field, the value at proposal and now) - never as a sentence; the stored `statusReason`, the audit and the events say
   only that the data changed. Each person's `statusReason` (`data-changed`) is written for them: "CatalogItem #99 Price was
   199.99 at proposal, now 189.99." - the key only if they may read it, the values only if they may read the field (else
   ***), through the value safety net; an entity they may not read reads "a record you may not see changed". When the
   difference is a Guid or date on an inserted row in a column the volatile rules would accept, it adds "That value differs
   every run - mark it volatile in vetoable.json."

## Written limits
- A per-run value outside these limits (a random number, a counter, a value in another table) still makes the change
  Stale; the stale reason names it.
- `volatileJson` paths are simple member paths (`$.A.B`), no arrays or filters.
