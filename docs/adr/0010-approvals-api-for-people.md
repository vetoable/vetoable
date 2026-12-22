# ADR 0010: The approvals API and UI for people

Status: accepted (2026-12-09). Sprint 3, epic E7 (T7.1-T7.3).

## Decision
- `MapVetoableChangeSets(prefix)`: list, details, propose (a person's own change, maker-checker), approve, reject, withdraw,
  apply, revert. Every operation goes through `ChangeSetService`, so the rules are the ones in-process: CAS, rights re-read,
  the author never approves.
- Who: a person signed in (`ChangeSetEventStream.Person`: not a machine, not an agent acting for someone; agents get 401 and use
  their tools). A person sees a ChangeSet if they are its author's subject or may approve it; anyone else gets 404, like a
  missing one. The list is filtered the same way.
- What a person sees (`PeopleView`): the diff of entities they may read (others only counted), every decision with its reason,
  the status reason (people-only reasons included), effects, and what they may do now (approve, withdraw, apply, revert).
  Someone who may not read every changed entity sees only the kinds of effects, never their texts (retro S3-5). Decisions on a
  revert, its stream and its buttons use the right over the original, at every level of revert of a revert (S3-1, R1, R3).
- Lists are newest first (retro S3-6).
- Errors: 403 forbidden, 409 conflict or wrong state, 422 refused by a rule (the text is written for people), 503 transient.
- The Blazor component `<VetoableApprovals/>` uses the same service and `PeopleView` in-process (Blazor Server); it does not go
  through HTTP.

## Written limits
- ~~The API is for token auth. With cookie auth the host adds antiforgery to the group.~~ Since ADR 0015 §4 Vetoable itself
  refuses a write without `X-Vetoable-Request` unless it carries a Bearer token; decisions take `If-Match` (§5).
- ~~The list reads up to 200 ChangeSets and filters them per person.~~ Since ADR 0015 §6 it is paged by keyset with views
  (all, waiting-for-me, mine); rights are checked on at most 5 store pages per request.
- The "key taken again" check of a re-inserted row looks past global query filters (sprint 3 tails): a row hidden by a filter
  makes the revert refused, not a database error.
