# Glossary

Vetoable has two vocabularies and one table between them ([ADR 0022](adr/0022-names-before-v0-1.md)). Developers (the
API, C#, `vetoable.json`, these docs) use the engineering words. People in the windows read the people's words. One
concept, one word in each.

| Concept | Developer (API, C#, json, docs) | People (windows) |
|---|---|---|
| What waits for a decision | change set (`ChangeSet`, `/changesets`) | suggestion |
| Making one | propose | "Asked by …" / ask for a suggestion |
| Waiting | `Pending` | Waiting for you / Waiting for others |
| The data moved | `Stale` | Out of date |
| Undoing an applied one | revert (`/revert`, `Reverted`, `RevertOf`) | Take back |
| The trial run | dry run | (never shown) |
| Approve vs apply | approve, apply | Approve; "Approving applies it now" on the last approval |
| AI | agent | assistant |
| A record | entity + key | its name (`displayName`) and a quiet `#99` |

A suggestion asked through the assistant reads "Priya · via ✦ Catalog assistant": the person first, then the assistant.

## The seven statuses

What a person reads on a card, and the status in the API:

| People | API (`ChangeSetStatus`) | Means |
|---|---|---|
| Waiting for you | `Pending` | you may approve it, and it waits for you |
| Waiting for others | `Pending` | it waits for someone else's approval |
| Approved | `Approved` | approved, not applied yet |
| Applied | `Applied` | written to the data, exactly as approved |
| Rejected | `Rejected` | someone said no; final |
| Withdrawn | `Withdrawn` | the asker took the request back before a decision |
| Out of date | `Stale` | the data (or the code) moved while it waited; nothing was applied |

Rarer endings have their own words too: Expired (`Expired`, nobody decided in time), Failed (`Failed`, it could not be
applied, with the reason), and Taken back (`Reverted`, applied, then taken back).

## Other names in the API

- `Person*` schemas (`PersonChangeSet`, `PersonEntityChange`, `PersonFieldChange`, `PersonEffect`): a change as a person may
  read it, with masks already applied. Not a "person" record.
- Effect: something sent after a change is applied (an email, a message), planned through `IVetoableOutbox`. People read
  "Will notify: …" or the effect's text.
- Profile: the most an agent may do (`agents` in `vetoable.json`).
- Take back in code: the built-in action `vetoable.revert`, and `[AgentAction(Undo = "...")]` / `"undo"` in `vetoable.json`
  name the action that takes another one back.
