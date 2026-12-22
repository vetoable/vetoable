# ADR 0024: The agent learns from people's reviews

Status: accepted (2026-12-18), the owner's decision with the recommended answers below; step 1 first. Spec first: openapi, then the windows spec. Nothing here changes v0.1.

Status note (2026-12-18): step 1 is free core. Steps 2 and 3 (lessons, rolling back, trial data, earned autonomy) are **Vetoable.Pro**, a separate commercial package built on the extension points of [ADR 0026](0026-free-core-and-pro.md); the trial mark and the review record's switch for it stay in the core. The text below is unchanged.

## Context

Every agent suggestion already ends in a fact a person made, written in the audit chain in the same transaction:
approved and applied, rejected (with an optional reason), withdrawn, expired, stale, failed, or applied and later taken
back. Today nothing reads those facts back. The agent makes the same mistake on Tuesday that a person rejected on Monday,
and the owner cannot see which actions the agent does well.

Learning must not weaken the one invariant: nothing is applied without its required approvals, and the agent acts with
the rights of the person it acts for. Model output, chat text and data from the app never become an instruction by
themselves.

## Decision

Three steps, each useful alone, each built on the previous one.

### Step 1: the review record (read-only; two stored columns, nothing else new)

Per agent and action, over a window: suggested, applied, rejected, withdrawn, expired or stale, failed, **taken back
after apply** (the strongest "wrong" signal), and **redone by a person** (rejected, then a person's own suggestion with
the same action applied to at least one of the same records within 7 days). Rejection reasons are listed, newest first.

- Computed from change sets and their audit entries; one count per suggestion, never per event (a retried approve or a
  replayed event cannot count twice).
- The rate shown is "applied and not taken back" over "decided" (pending ones are not decided). Small numbers show the
  count, not a percentage, below 10 decided.
- **Strict by design.** The rate counts withdrawn, expired, stale and failed suggestions as decided: a person's time was spent on them, so they are not left out to flatter the number. Only pending (and approved, not yet applied) are not decided.
- **Redone is narrow.** A person's own suggestion counts only with the same action and at least one of the same records; the same result reached with a different action, or by a direct edit, is not counted.
- **Counted by the store, not read through Core.** The change-set row gains `AgentId` (null for a person's own suggestion) and `ActionName`, both written at insert and never changed, with indexes on (ActionName, CreatedAt) and (AgentId, CreatedAt) that serve "window + action (+ agent)". The counts are one grouped query by agent, action and status; only the rejected suggestions are read, for their reasons and the redo search. No cap is needed, so the answer has no `truncated`.
- **Schema version 5.** The step from 4 to 5 adds the two columns and their indexes and fills them from the stored JSON ([ADR 0025](0025-vetoable-upgrades-its-own-tables.md) §8); Vetoable upgrades its own tables from the first release. Schemas older than 4 never shipped and stop with a plain message.
- Who may see it: a new right, `CanViewReviewRecordAsync`, default false, like agent runs. The right shows the counts of every
  agent and action; only the reasons are scoped per suggestion. Reasons are shown only for
  suggestions the viewer may see (the existing per-change-set visibility).
- API `GET /vetoable/review-record?agent=&action=&from=&to=`; a "How the assistant is doing" page in the console.

### Step 2: lessons a person approved

A **lesson** is a short instruction for one action (or one entity), for example "Prices of clearance items are cut by
at most 15%". It reaches the agent only after a person approved it.

- **Who writes a lesson.** A person writes it, or the system drafts one from rejection reasons and redone suggestions
  ("3 of the last 5 price cuts over 15% were rejected: 'too deep for clearance'") and a person edits it. A draft is a
  suggestion like any other: it goes through a change set (action `lessons.add`), the policy says who approves it, and
  the audit chain records it. A model-drafted lesson is never active before that approval.
- **What a lesson can do.** Add text to the agent's instructions for that action only. It cannot change rights, limits,
  policies or required approvals, and it cannot mention a tool the action does not have. A lesson is data the person
  read, not code.
- **Size and order.** At most 5 lessons per action and 1,000 characters in total reach a run; newest approved first; the
  run records which lesson versions it used (in the run's steps), so a result can be traced to them.
- **Off at once.** A lesson can be switched off by anyone who may approve lessons, without a change set (switching off
  only removes text, it can never widen what the agent may do), and it is off for the next run.
- **Did it help?** The review record (step 1) shows each action before and after a lesson's activation date. Nothing is
  promoted automatically.

Storage: `vetoable.Lessons` (Id, Action or Entity, Text, Version, Status Active/Off, ApprovedBy, ChangeSetId) in the
app's database, EF and memory stores with one contract suite; written by the apply of `lessons.add` in the same
transaction as its audit entry.

### Rolling learning back

Learning is a set of versioned records, so going back is a write of the same kind, never a migration. Four levels, from
narrow to wide; none needs a second person, because each one only removes text from the agent's instructions:

1. **One lesson off.** The lesson is Off for the next run; its history stays. Switching it on again is a new approval.
2. **One lesson back to an earlier version.** An edited lesson keeps every version; "back to version 2" makes version 2
   the active text (an approval was already given for it), and the run's steps record the version used.
3. **Everything learned since a date.** "Back to how it was on 10 March": every lesson approved after that date goes Off,
   every lesson edited after it returns to its version of that day. One write, one audit entry `LearningRolledBack`
   {to, lessons}, shown in History. The same date can be undone by switching the lessons back on (with approval).
4. **Learning off.** One switch in Admin (and `options.Learning = false` in code): no lesson reaches any run, the review
   record keeps counting. The lessons stay stored and come back as they were when the switch is turned on.

Taking back the `lessons.add` change set itself (the existing take-back, ADR 0009) also works: it removes that lesson
like any other applied change.

**Automatic switch-off.** After a lesson's activation, the review record compares the action's last 20 decided
suggestions with the 20 before the lesson. If "applied and not taken back" fell by 15 points or more, or two suggestions
that used the lesson were taken back, the lesson goes Off by itself, with the reason in History and on the bell for the
people who approve lessons. The system may switch off on its own, never on: switching on always needs a person.

### Trial data and real data

1. **A database is a world.** Lessons and the audit chain live in the app's database, so a test environment learns apart from production by construction. Nothing copies lessons between databases.
2. **Trial suggestions.** A suggestion may be marked `Trial` when it is created (a demo, a rehearsal, staff training, a lesson being tried), never later. Trial suggestions are left out of the review record and of lesson drafts, are marked in every window, and the review record shows them only behind its own switch. The mark cannot be changed after creation: *no tidying the numbers afterwards.*
3. **A lesson on trial.** A newly approved lesson may start as `Trial`: it reaches trial runs only. A person compares the trial suggestions with and without it and then switches it on for everyone (an approval, like switching on).

### Step 3: earned autonomy (later; a separate ADR)

When an action's review record is good enough, the system **suggests** an auto-approval rule ("price cuts up to 5% on
items with stock over 100: approved by the policy, not by a person"). The rule itself is a change set a person approves,
it is narrower than the action, it is shown in every card it approves, and it can be switched off at once. Never for
actions or fields marked `[RequiresApproval]`.

## Rules (each with what it rules out)

1. **Facts come from the audit chain only.** No counter in memory, no second log. *Numbers that differ after a restart.*
2. **One count per suggestion.** *A retried approve or a replayed event counting twice.*
3. **A lesson reaches a run only after a person approved it, through a change set.** *A model, a chat message or app
   data writing its own instructions.*
4. **A lesson is text for one action; it never widens rights, limits or approvals.** *Learning as a way around the policy.*
5. **Switching off needs no approval; switching on does.** *Waiting for a second person to stop a bad lesson.* The same
   holds for every rollback level and for the automatic switch-off: going back only ever removes or restores approved
   text, so it can never widen what the agent may do.
6. **The run records the lesson versions it used.** *A result nobody can trace.*
7. **The review record and reasons follow the viewer's rights.** *Learning as a way to read other people's suggestions.*

## Owner decisions

| Question | I recommend |
|---|---|
| Build step 1 now, step 2 right after, step 3 later? | Yes |
| "Redone by a person" window | 7 days |
| Who approves a lesson | The same people who may approve the action it is for |
| Lessons per action that reach a run | 5, and 1,000 characters in total |
| Automatic switch-off when quality falls | Yes: a fall of 15 points over the last 20 decided, or 2 take-backs |
| Trial mark on suggestions and lessons on trial | Yes; the mark with step 2 |
