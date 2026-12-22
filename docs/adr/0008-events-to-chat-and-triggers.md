# ADR 0008: ChangeSet events to people and agents; triggers

Status: accepted (2026-12-08). Sprint 2, epic E5b (T5.5-T5.7). Builds on ADR 0005 (events in the same write, outbox, dispatcher)
and ADR 0007 (agent loop).

## Problem

A chat that proposed a change must learn what happened to it ("Jordan approved 1 of 2", "Applied", "Stale") without polling,
a reconnecting browser must not lose events, the agent that proposed must be able to continue ("it was applied - tell the
customer"), and a domain event of the app ("a payment failed") must be able to start an agent run that proposes a change.

## Decision

### 1. The store reads events back (one truth)
`IChangeSetStore.GetEventsAsync(changeSetId, afterVersion)` returns the events of one ChangeSet, ordered by version. They are
the rows written with each transition (ADR 0005 §1), so a reader never sees an event of a transition that did not commit and
never misses one that did. No second copy of events exists.

### 2. People: a server-sent event stream (T5.5)
`MapVetoableChangeSetEvents(pattern)` serves `text/event-stream` for one ChangeSet. Who may listen: the author's subject, or a
person who may approve the action (the same gate as approve). Anyone else gets 404, like a missing ChangeSet. Each event is
sent with `id: {changeSetId}:{version}`; a reconnect with `Last-Event-ID` resumes after that version. The stream ends after a
terminal event. Payloads are the CloudEvents of ADR 0005: status, counts and the reason written for people - no field values.

### 3. Agents: resume the conversation on an event (T5.6)
`AgentResumer` is an `IVetoableEventHandler`. When a ChangeSet that a run of the built-in agent proposed moves, it loads that
conversation from `IAgentConversationStore`, adds one user-role message with the AgentView of the ChangeSet (never the
people-only reason), runs the agent, and saves the conversation together with the event id. A reason an approver types when
rejecting is free text and may name data the agent may not read, so by default the agent gets only "A person rejected it"
(founder's decision of 09.12.2026, retro A4); the host can turn reasons on with `VetoableOptions.ShowRejectReasonsToAgents`.
Reasons Vetoable writes about internals stay people-only (E4/V2). Events that wake the agent: applied, rejected,
stale, failed, expired, withdrawn (approvals in between are for people's streams); the host can change the list. Delivery is at least once; an
event id already saved is skipped, so the agent handles each event once in the conversation. A crash after the run and before
the save repeats the run (written limit: the agent may propose again; proposals are only proposals). A run whose model call
failed before it proposed anything is not handled: the handler throws a transient error and the dispatcher delivers the
event again; a run that already proposed is saved as handled, so a redelivery never proposes twice (sprint 2 retro A1, B1).
The link "this ChangeSet was proposed by this conversation" is written by `IAgentConversationStore.LinkAsync` as soon
as the tool returns (`AgentRunRequest.OnProposed`, before any step reaches a reader), not with the conversation's save, so a run that loses its save or whose reader stops still gets its events
(retro A2, B2). The notification reaches the model as a user-role message marked as a Vetoable notification; an approver's reason
is hidden by default (see above). That message is the model's only: the conversation people read (`ChatProjection`, ADR
0016 §19) never carries its text or its JSON. It is one `notice` part with the change's id and status and the words "Your
suggestion was applied."; the chat names the suggestion by its card ("Your suggestion “Change price · Adventurer GPS Watch”
was applied."). The turn is known by its mark, never by its text: the server sets the message's `vetoable.notice`
property ("{changeSetId} {status}"), and nothing reads a text's prefix - a person who types "[Vetoable notification ..."
is shown as typed, to people, in the operators' run view and to the model (review of PR #104). Nothing is released yet:
the only conversations stored without the mark are in dev and trial databases, which are reset; their notifications read as
the user's text until then (rehearsal 4, 15.12.2026).

Limits written down (sprint 3): the SSE stream re-reads the ChangeSet and the listener's rights on every poll (cost: two reads
and one authorizer call per poll and connection, retro B5); a host's approve policy should not depend on the status, or an
approver loses the stream before the final event (B6); a stream ends after 30 minutes (configurable) and the client resumes with
Last-Event-ID (S3). Only action tools make a `Proposed` step (A5); the answer of a proposal is finished even if the run's time
ends right after the commit (B7).

### 4. Triggers: a domain event starts a run (T5.7)
`v.AddTrigger(name, map)` maps a domain event's JSON to an `AgentRunRequest` (the agent, optionally "on behalf of" a configured
user, and the first message). The app raises it with `IVetoableOutbox.Enqueue("trigger:{name}", ...)` in its own transaction
(ADR 0005 §7): the trigger exists only if the app's change committed, and the dispatcher delivers it at least once.
Proposals made by a trigger run have `InitiatorKind.Event`. Idempotency: the trigger's outbox row id is the run's id; a
repeated delivery of a run that already saved its conversation is skipped.

## Consequences
- One more store method; both stores implement it and share the contract tests.
- The resumer and triggers keep conversations in the host's store (`IAgentConversationStore`, compare-and-swap saves); an
  in-memory one ships for tests and demos, an EF one is sprint 3 (with the approvals UI).
- One writer per conversation: a user's message and an event that arrive together - one save wins, the other run fails and is
  retried (the dispatcher retries events; the user sends again).
