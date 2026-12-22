# ADR 0003: Allow-lists instead of deny-lists, and one exit to the agent

Status: accepted (2026-12-07). Completes ADR 0002.

## Context

The re-check after ADR 0002 broke the same mechanism again (N1-N5, N9, root of B14): "complete or refused" and "canonical
values" were deny-lists with a fallback branch (`_ => v.ToString()`, allowed `FromSqlQuery`, trust in `IsLoaded`, only
`INavigation`). Every new data shape found the fallback. It also found an equality oracle for sensitive values (N6), a sensitive
key reaching the agent (N7), and that `AgentView` was not the only exit (N10). The bar is 10, minimum 9.

## Decision

1. **Values: a closed set, checked at startup.** Every mapped property must have a provider type in a fixed set (text, numbers,
   bool, Guid, date and time types, `byte[]`, enums, primitive collections of these). The diff formats the *provider* value
   (after the property's `ValueConverter`). The model is checked when Vetoable starts; an unsupported property stops startup with
   a list of what to fix. At run time an unknown type is an error, never `ToString()`.
2. **Commands: only `SaveChanges` and LINQ queries.** Anything else (bulk update/delete, `ExecuteSql*`, `FromSql*`, `SqlQuery*`)
   is refused *before* it reaches the database, in dry-run and in apply.
3. **Cascades: checked by fact.** For every deleted row (also a row created earlier in the same run: existing rows may have
   been moved under it, final review 5, R6) and every foreign key that points at it with a database-side `Cascade` or `SetNull`
   (navigation or not, many-to-many join rows included), the dependents are read from the database, ignoring query filters: one
   query per foreign key and SaveChanges (final review 7). Every one of them must be handled by the action: deleted, or its
   foreign key written to another value (never EF's memory: a stub may carry a stale foreign key, and a foreign key that is not
   written is not moved; final reviews 6 and 7, F3-fake, F3-mod). A dependent that is not handled: refused.
4. **Keys.** New rows with generated keys are `+n`; after every `SaveChanges` their real keys are registered too, so a foreign
   key written after an intermediate save is still `+n`. Types are compared by their root type (inheritance). A reference to a
   new row is typed (`FieldChange.Ref`), so a text that happens to be "+1" is never rewritten.
5. **Time.** `IVetoableValues.UtcNow()` is the time the change is stamped with: recorded at dry-run, replayed at apply, so the
   approved value is written. Rules that must hold when the change happens (deadlines, expiry) use
   `IVetoableValues.UtcNowForRules()`, which is always the real time; if a rule fails at apply, the ChangeSet fails.
6. **One exit to the agent.** `AgentView` is the only code that turns data into agent output: model, entities, rows, query
   checks, diffs (keys and foreign keys of sensitive or hidden keys are masked), ChangeSet status and errors. Agents may not
   write sensitive fields through `update_fields` (closes the equality oracle). `StatusReason` stores only messages written for
   people; anything else becomes the exception type.
7. **Identity fails closed.** A token is a person only if it carries a sign of a signed-in user (`scp`, `idtyp=user`,
   `auth_time`, `sid`, `amr`) and no sign of a machine; hosts can replace the rule.

## Consequences

- Some models will not start until their unusual types get a converter. That is the point: refuse what cannot be shown.
- Actions that read through `FromSql` must use LINQ instead. Stored procedures that write are not supported in actions.
- An action that writes an agent's input into a sensitive field still tells the agent whether the value changed (empty diff).
  Keep the action out of agent profiles, or declare the entity read-only: an agent's suggestion that writes a read-only entity is
  refused ([ADR 0033](0033-read-only-for-assistants.md), which replaces the earlier advice to mark the field `[AgentReadOnly]`:
  on a field the mark stops direct edits only).
- Still not covered (written as limits): `SaveChangesInterceptor` changes (B18), side effects outside the database in dry-run (B19).
