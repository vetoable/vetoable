# ADR 0022: Names before v0.1

Status: accepted (2026-12-15). From the owner-approved product map (§5, §8 L). No users yet: renaming now is nearly free,
after v0.1 it is a breaking change.

## Principle
Two vocabularies, one table between them. Developers (API, C#, vetoable.json, docs) keep the engineering words; people in
the windows read the people's words. One concept, one word in each.

| Concept | Developer (API, C#, json, docs) | People (windows) |
|---|---|---|
| What waits for a decision | change set (`ChangeSet`, `/changesets`) | suggestion |
| Making one | propose | "Asked by ..." / ask for a suggestion |
| Waiting | `Pending` | Waiting for you / Waiting for others |
| The data moved | `Stale` | Out of date |
| Undoing an applied one | revert (`/revert`, `Reverted`, `RevertOf`) | Take back |
| The trial run | dry run | (never shown) |
| Approve vs apply | approve, apply | Approve; "Approving applies it now" on the last approval |
| AI | agent | assistant |
| A record | entity + key | its name (`displayName`) and a quiet `#99` |

## Renames (all before v0.1)
- `/vetoable/agent/runs[/{id}]` → `/vetoable/agents/runs[/{id}]`; `/vetoable/agent/chat/conversations[...]` →
  `/vetoable/agents/chat/conversations[...]`. One form, `agents`. The old paths answer 404. `runs` and `chat` are reserved
  agent ids (they would shadow the agent's own routes).
- `DeliveryOptions` → `VetoableBackgroundOptions` (the options of `AddVetoableBackground`).
- `VetoableBuilder.UseJson(string)` becomes internal (tests); apps use the file (`UseJsonFile`, or `vetoable.json` found by itself).
- `<VetoableApprovals/>` (Blazor, in-process) is `[Obsolete]`: the windows (`<VetoableInbox/>` and the console) are the
  approvals UI.
- The per-change event stream `/vetoable/changesets/{id}/events` is removed: no window uses it, and the shared stream
  `/vetoable/events` (ADR 0017) covers the list and the card.

## New, for the windows (ADR 0016 §22, product map §6)
- `approverNames` on a change's own answer: the people who may approve it, by name - only when approvers come from the
  `Vetoable:Approvers` list; null with a custom authorizer (membership is asked one person at a time there, a group cannot
  be listed).
- `appliesOnApprove`: true when this person's approval is the last one needed and the change applies right away
  (auto-apply on), so the window can say "Approving applies it now".
- `GET /vetoable/agents/chat/conversations`: my conversations with the assistant, newest first; staff only, never anyone
  else's.

Kept: `Person*` schema names (described in the glossary), `AcceptWeakGuard()` (honest name; it degrades `/health`).
