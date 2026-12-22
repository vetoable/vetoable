# ADR 0013: Bridge to Microsoft Agent Framework approval requests

Status: accepted (2026-12-08). Sprint 5, T11.3.

## Problem
Teams that already run agents on Microsoft Agent Framework (or any Microsoft.Extensions.AI host with `FunctionInvokingChatClient`)
have their own approval UI for tool calls: `ToolApprovalRequestContent` → the person answers → the call runs or not. Vetoable
must fit into that, not replace it.

## Decision
- `ApprovalBridge.WithUserConfirmation(toolset.CreateTools(principal))` wraps every proposing tool in
  `ApprovalRequiredAIFunction`; read tools are never wrapped. The host's own approval UI then asks the person in the chat
  "submit this for approval?" before any ChangeSet exists.
- `ApprovalBridge.PreviewAsync(services, request, person)` runs the same checks and dry run as a proposal and stores nothing:
  the host shows what would change (entities the person may not read are only counted; then effects as kinds only).
- Yes → the tool runs → a ChangeSet is proposed and approved by checkers in Vetoable as always (the chat "yes" is the author's
  consent, never an approval: maker-checker stays). No → nothing is made.
- `ChangeSetService.PreviewAsync(action, author)`: a dry run behind the same rights checks as `ProposeAsync`.

## Consequences
- Vetoable.Agent depends on Microsoft.Extensions.AI.Abstractions 10.11 (the approval types are experimental, MEAI001).
- A preview and the proposal after "yes" are two dry runs; if data changes in between, the proposal shows the new diff.
- The preview reads effects as people do (`EffectText.ForPeople`: a new row's placeholder is "the new Refund", never a raw
  `{{ref}}`). It hides entities the person may not read but does not check row scope, like `PeopleView` before approval:
  the rows are checked when the person's proposal is approved (ADR 0006).

## The staff chat (14.12.2026)
- Agents refer to records by name; the card carries the link. The built-in agent's instructions say so: a record by its
  name (its displayName), a proposal as "the change I proposed", never an id or a key. The chat turns this turn's proposal
  id, if the model writes it anyway, into a link chip titled with the card; other ids are the instructions' job.
- One assistant turn is one block in a fixed order - the answer, this turn's proposals, the work - whatever order the
  parts come in (design §4 "Staff chat"). For that the staff projection adds a `refused` part (the tool, and the words of
  the rule or check that refused it - what the runs window already shows the same person) and a step's `summary` is the
  entity it was about, a name, never what it read. A customer gets neither.

## Records by name (14.12.2026, ADR 0022)
The built-in agent names records the way people do - by their name (`displayName`, ADR 0019 §7), never by an id or a
GUID - and says "suggestion", not "ChangeSet". Its instructions say so, and a fixture run checks that no reply carries a GUID.

