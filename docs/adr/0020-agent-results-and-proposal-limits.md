# ADR 0020: Large tool results, the history window, and proposal limits

Status: accepted (v0.1, 13.12.2026). Extends ADR 0007 (the agent loop and its limits).

## Context

A tool result enters the model's history whole: one `query` over a big table can fill the context, cost a run's budget
and push out what the person asked. Conversations grow with every run and are sent whole. And nothing stops a run - or
an agent over many runs - from filling approvers' inboxes: the same proposal twice is two cards.

## Decision

1. **A tool result is capped before it enters the history** (`AgentLimits.MaxToolResultChars`, default 16 000). What the
   model gets says so, in words it can act on, and what was cut is said in one `vetoable_cut` object, so it never
   overwrites a field of the result (a result may have its own `total` or `note`). A list keeps its first whole rows -
   `{"rows": [...], "vetoable_cut": {"shown": k, "total": n, "note": "Showing the first k of n rows; ask with a narrower
   query."}}`; the largest list in an object is cut the same way, with `"list": "<field>"`. Anything else is cut at whole
   values and stays JSON: a long text ends in "…", "…" marks where items or fields were left out, and a number, an id or
   a text shorter than 24 characters is shown whole or not at all - never shortened into another plausible value
   (`"12345"` never becomes `"123"`). Text that is not JSON is cut back to a separator, then "…" and "[Showing the first
   N of M characters; ask with a narrower query.]". The run record keeps what the model got - the runs window shows
   exactly that, and says "The full result is stored" - and the full result beside it, for operators (`fullResult` on
   the result in the record, never sent to the model).
2. **The history the model sees is a window** (`AgentLimits.MaxHistoryMessages`, default 80): the newest messages that
   fit, where a tool call and all its results are one unit - kept or dropped together, never split, so the model never
   sees a result without its call or a call without its result. The latest unit is always kept. The stored conversation
   is not changed.
3. **Proposals are limited** - per run (`AgentLimits.MaxProposalsPerRun`, default 5) and per agent per window
   (`MaxProposalsPerAgent` in `ProposalWindow`, default 20 an hour, across runs of the same agent). Past a limit the
   proposing call is not run; the model gets why, in words ("At most 5 changes per run: ask the person before proposing
   more."), and the refusal is logged. The per-agent window is counted in memory, per process (in the sandbox, per
   cell): it starts again when the process restarts, and several processes each count their own. The change store has
   no cheap count by acting agent and creation time yet; counting from the store is v0.2.
4. **An instant repeat is merged; any other twin is a new card that says so** (owner decision, 13.12.2026). A *twin* is a
   pending change by the same author (the same person, of the same kind, through the same agent) whose diff has the
   same fingerprint.
   - An identical proposal - a twin with the same action and the same arguments - made in the **same run**, or within
     `AgentLimits.DuplicateWindow` (default 10 minutes) of the twin's creation, is an instant repeat: the call answers
     with that change - `{"changeSetId": …, "merged": true, "note": "The same change is already waiting for approval;
     no new one was made."}` - no card is made, and it does not count toward the limits.
   - Otherwise (an older twin, or the same diff with other arguments such as another reason) a **new card** is made,
     with its own arguments and reason. Every card shows its pending twins: `samePending: [{id, createdAtUtc}]` - only
     twins the reader may see - and `samePendingText`, a people-ready line from the server: "The same change is
     already waiting for a decision — card from 7 Dec." followed by what approving both does, by the rows the change
     touches: new rows only, "Approving both applies it twice."; updates or deletes only, "Only one of them can be
     applied; the other will go out of date." (its "before" no longer matches); both, "Approving both may apply part of
     it twice." The windows show it as an
     amber line on the card and the compact card, "card from 7 Dec" linking to the twin. Twins are found when a card is
     read, so the line goes away once the twin is decided.
5. The libraries keep depending only on `Microsoft.Extensions.AI`; the approval bridge (ADR 0013) is checked against the
   real Microsoft Agent Framework in a test project only.
