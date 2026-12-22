# ADR 0033: Read-only for assistants holds for every suggestion, not only for direct edits

Status: accepted (2026-12-20). Amends the last consequence of [ADR 0003](0003-allow-lists-and-one-exit.md) and the list of
facts in [ADR 0011](0011-one-line.md) §4. No schema change, no new public type or protocol field.

## Problem

`[AgentReadOnly]` on a class said "Agents may read it but never propose changes to it", and `"readOnly": true` for an entity
in `vetoable.json` said "any proposal that changes it is refused". Only a direct edit (`vetoable.update_fields`) was refused.
An assistant's suggestion made through an action of the app whose method writes the entity was made, and applied when a person
approved it. Since [ADR 0019](0019-what-the-eshop-trial-changed.md) §4 a direct edit needs `directEdit` on the field, and a
`directEdit` field of a read-only entity stops startup: so the mark on an entity refused nothing at all that was not refused
without it.

No ADR said an action of the app is exempt. ADR 0003 pointed the other way: it tells the app to mark a field
`[AgentReadOnly]` so that an action which writes it stops being an assistant's.

## Decision

**1. The promise holds for an entity.** An assistant's suggestion whose dry run creates, changes or deletes a row of an entity
declared read-only is refused, whatever action it runs. The same for a row of a class derived from a read-only class, for a
field of an owned type of a read-only entity (it is part of the owner's row, ADR 0027), and for a row of a link table (a
many-to-many table without a class of its own) with a read-only entity at one of its ends: adding or removing the link changes
what that entity is linked to.

**2. Whose suggestion is an assistant's.** One whose author is an assistant or a person acting through an assistant
(`Principal.ActingAgent`), or one the caller says an agent started (`InitiatorKind.Agent`). A person who asks for the change
themselves, in the console or over the API, is not affected: read-only is about what an assistant may suggest, not about what
the app's own code may do for a person. A take-back is a person's (ADR 0009).

**3. Where it is asked.** In `ChangeSetService`, the single writer of suggestions, so there is one rule and not one per way in:

| When | What is judged | Answer |
|---|---|---|
| Propose (MCP tools, the built-in agent, the HTTP API for a person acting through an assistant) | the dry run's diff, before anything is stored | refused; no suggestion, no audit entry |
| Preview (what a chat shows before "submit", ADR 0013) | the same diff | refused the same way |
| Apply | the stored diff, by what is declared **now** | the suggestion ends as Failed with the sentence and "Nothing was applied."; the action's method does not run |

The check at apply is there because the declaration is the running app's: a suggestion can wait across a deployment that
declares the entity read-only. It is asked once, before the method runs: the declaration cannot move inside one process, and
an apply writes exactly the entities of the approved diff (the fingerprint, R3).

What is declared is read from the app's model and `vetoable.json`, not from the model an assistant is shown, so an entity that
is hidden as well is still protected.

**4. A read-only field stays what it was.** A field declared read-only is never a direct edit, for assistants and for people,
and an assistant is told it is read-only. An action of the app that writes it is not stopped. The reason: the fields that carry
this mark are the ones the app itself writes on every save (`CreatedAt`, `UpdatedAt`, a row version: `vetoable init` suggests
exactly these), so refusing every assistant's suggestion that touches one would refuse most of them. To keep an assistant away
from a field, keep the action that writes it out of the assistant's profile, or declare the entity read-only. The XML doc, the
reference and the settings page say this in these words. ADR 0003's advice to mark such a *field* `[AgentReadOnly]` is
replaced by this paragraph.

**5. The words.** For people and assistants alike: "An assistant may not change Invoice: it is read-only for assistants. A
person can ask for this change themselves." For a link: "An assistant may not change what Invoice is linked to (InvoiceTag):
Invoice is read-only for assistants. ...". When the assistant may not know the entity exists (it is hidden, or outside what the
assistant or its person may read), the sentence is for people only (the log, the person's card) and the assistant gets the
generic refusal, as for every text that names what it may not see (ADR 0004 §8). For a link this is asked of every end of the
link table, not only the read-only one: the table's name is made of the names at its ends, so one hidden end makes the whole
sentence for people only.

## What it does not cover

- The approval bridge's preview (`ApprovalBridge.PreviewAsync`, ADR 0013) is asked as the bare person, the one who decides in the
  chat, so it shows the diff; the propose that follows runs as the person through the assistant and is refused. Nothing is
  stored either way. Left so: the preview is that person's own look at the call.

- A join entity with a class of its own is an entity like any other: declare it read-only itself.
- Rows a database trigger writes are not in a diff (ADR 0004 §3 shows declared triggers as effects, not rows).
- An app that used the mark on an entity only as a hint, while an assistant's action writes it, must take the mark off: the
  sample shop did (`OrderLine`, whose refunded amount the refund action writes).

## Failure rows

| What happens | Result |
|---|---|
| The action writes a read-only entity and an ordinary one | the whole suggestion is refused: a suggestion is one unit |
| The action only reads the read-only entity | not affected |
| A delete cascades to rows of a read-only entity | the rows are in the diff (ADR 0003 §3), so it is refused |
| The entity is declared read-only after an assistant's suggestion was approved | Failed at apply, nothing written, the audit chain still verifies |
| The mark is taken off while a suggestion waits | nothing to refuse: it applies |
| The core without the EF adapter (a custom runner) | the semantic model's read-only entities are asked; link tables and hidden entities are the adapter's knowledge |
| A person's own suggestion on the same action | made and applied as before |

## Tests

`ReadOnlyForAssistantsOnEveryProvider` (SQLite, PostgreSQL, SQL Server): create, change, delete, a derived class, a link table,
two entities in one change, a hidden entity, the tool's answer, the declaration changed before apply, a person's own
suggestion; the rule broken on purpose in ten ways, each caught.
