# ADR 0016: The data the embeddable windows need lives in the library

Status: accepted (2026-12-09). Sprint 6, epic E2 (design: embeddable windows, §6, §19, decisions table). Extends ADR 0015.

## Context
The windows (records, audit, agent runs, agents, chat) talk to `/vetoable/*` only (ADR 0015). Until now the sandbox served
their data itself (`Api/Verify.cs`, `Api/AgentSees.cs`, its own run trace). The demo may show only what the library ships, so
that data moves into the library, behind the same contract (`openapi/vetoable.json`) and the same rules: rights decided on the
server for each answer, pages by keyset, errors as `VetoableProblem` with a code.

## Decision
1. **Record index.** `ChangeSetRecords(ChangeSetId, Entity, Key)` says which records a change touches. The store writes it in
   the same write as the change: at propose from the diff (keys of existing rows; a new row's placeholder `+n` is not a record
   yet) and whenever the change carries the diff of its apply, with the real keys. A record never points at a change that did
   not commit, and an applied change is found by the key its new rows really got. `ChangeSetPageQuery.Record` filters a page by
   it (`GET /changesets?record=Order:10249`).
   A key is the one format diffs use (`RecordKey`): one part as it is; a composite key joins its parts with "," and escapes
   "\" and "," inside a part, so ("a,b", "c") is `a\,b,c` and ("a", "b,c") is `a,b\,c` (review E2-1).
2. **Record badge and history.** `GET /records/{entity}/summary?key=` (waiting, approved, `capped`, newest change) and
   `.../history?key=`. The key is in the query: it may hold "/", which ASP.NET Core leaves as `%2F` in a path value (review
   E2-2). Past 100 open changes the badge says `capped: true` and its counts are a floor (review E2-3). The history is the
   record's changes, newest first, each with its audit entries. Both answer only a person who may read the entity
   (`CanReadAsync`) and the row (`IRowScopeCheck.CanSeeRowAsync`, ADR 0006); anyone else gets 404, like a record that does not
   exist. Only changes the person may see count (author's subject, or someone who may approve). The summary reads at most
   5 store pages of 100 per question.

## Written limits
- `GET /audit` pages by seq. An entry that commits late with a seq behind a reader's cursor (a slow transaction) is not on
  that reader's later pages; a read from the start has it (the same limit as ADR 0015 §6). The export closes this for its
  snapshot by waiting for gaps below its head; a gap still open after 2 s is taken as a rolled-back transaction (seqs are
  not reused, and SQL Server leaves gaps on restarts).
- Verify of the whole log, and the export, run inside the request and read the whole log: on a large log they are long
  requests. A background job with a result is for later.
- Records are matched with the database's collation, like the app's own keys there (SQL Server's default is
  case-insensitive: "abc" and "ABC" are one key in the app's table, and one record here).
- A key longer than 512 characters is not indexed (the change is still proposed and shown; the record filter misses it).
  Vetoable says so once per entity in `VetoableHealth` (review E2-4).
- `ChangeSetRecords` is a new table: the schema stamp goes to 2, so a database of an earlier preview stops with the plain
  "older preview" message (ADR 0015) and must be recreated (no release has shipped).
- A deleted row is out of every row scope, so a person with a row scope sees no badge or history for it; people without a
  row scope on that entity still do. The card differs since ADR 0006's amendment of 2026-12-20: the suggestion that deleted the row is
  judged by the row's last values, so whoever saw the row still reads that card.

## Decision (E2 PR5): the audit log
3. **Who reads the log.** `IVetoableAuthorizer.CanReadAuditAsync` is new and closed by default (a default interface method
   that says no). The one line's authorizer reads the ids in `Vetoable:Auditors`; the ASP.NET Core authorizer uses the policy
   `vetoable:audit` when the host defines one, else the same list. Only a person (not an agent, not for someone) is an
   auditor. Anyone else reads the entries of one change they may see (`?changeSet=`), which windows 2 and 5 need.
4. **Pages, verify, export.** `GET /audit` pages by seq (oldest first) with filters by change, record, person (their own acts
   and an agent's for them) and time (`AuditRow.AtTicks`, comparable on every provider). `GET /audit/verify` checks the hash
   chain of one change (`AuditChain.Verify`) or, for auditors, of the whole log in one pass over pages (`AuditVerifier`):
   every entry links to the one before, every change has one entry per version, no entry without its change. Problems carry a
   code. `GET /audit/export` is one snapshot (review E2A-1): it fixes the head seq first (`GetAuditHeadAsync`), waits up to
   2 s for gaps below it (a transaction that took its seq and still commits, as the events stream does), then writes every
   entry up to the head and, last, `{"verify": ..., "upToSeq": head}` - the whole log up to that same head. A chain that goes
   on past the head is not "entries missing".

## Decision (E2): the card is ready for people
5. **PersonChangeSet carries what a card shows** (the sandbox computed it itself; names as the windows' client expects
   them): `actionLabel` (`[AgentAction(Label = ...)]`, else the description, never the code name), `title` (the label, money
   arguments in the app's currency, the records it changes), `summary` (its free-text argument, to tell similar changes
   apart), `whyYou {code, params, text}` from the requirement (take-back, declared in code, money, decision about a person,
   the app's policy). Each field of `changes` has a `label`, a `type` (`[Money]` marks money; `VetoableOptions.Currency`
   names it; values stay invariant strings the window formats with Intl), and each effect a `text` without placeholders.
   On the change's own answer (GET by id and every decision) a pending change reads its rows now (`ICurrentValues`), only
   rows the person may see (row scope): a field whose data moved since it was proposed has `now`, and `outOfDate` says
   approving it would find it stale (a row deleted meanwhile counts). Lists leave `now` out and `outOfDate` null: one read
   per row of every change in a page would cost more than a list may.

## Decision (E2): the agent's runs
6. **A run is a conversation of the built-in agent** (`AgentConversation`): it now keeps when it started and last moved,
   and what started it (`chat` or `trigger`); its row has `SubjectId`, `SubjectKind`, `AgentId`, `Kind`, `CreatedAtTicks`,
   `UpdatedAtTicks` for `IAgentConversationStore.ListAsync` (keyset by start, newest first, filters by subject, agent and the
   change it proposed). `GET /agent/runs` and `/agent/runs/{id}` (steps in pages of 50: messages, calls, exactly what the
   agent got back, refusals, proposals). A person sees the runs that acted for them; `CanViewAgentRunsAsync` is new and closed
   by default (`Vetoable:AgentOperators`, or the policy `vetoable:agent-runs`); anyone else gets 404 for a run, like a missing
   one. The approver of a change does not see the run that proposed it unless it acted for them or they are an operator: the
   run holds what the agent read for its subject. **An agent operator sees everything agents read on behalf of anyone**: the
   rows and fields the subject could see (and, with the customer chat, customers' own texts), without a check of the operator's
   own rights to that data. That is the job of an AI-oversight role; hosts grant it narrowly, as they would read access to
   every user's mailbox. Anyone who may see a change gets `agentWork` (called `origin` until [ADR 0029](0029-evidence-formats-version-2.md) §11) on its own answer: how an agent came to it - started by a
   chat, a trigger or MCP, when, how many steps, the tools' names, the entities it read (those the person may read too), and
   whether something refused it along the way. Names only, never values or record keys: what a run read stays with its subject
   and operators. A narrower step view for approvers is for v0.2. The change's own answer carries `runId` when the person may see the run, so a
   card links "How the assistant got here" without a list request. The events stream's `run.updated` (ADR 0017) is for later:
   the conversation store would signal when a run gains steps.

## Decision (E2): what an agent sees
7. **The agents' window reads the agent's own view, never a copy.** `GET /agents` lists the profiles (declared, or the
   default every agent gets when none is declared): administrators only - `CanAdministerAsync` is new and closed by default
   (`Vetoable:Admins`, or the policy `vetoable:admin`). `GET /agents/{id}/view?for=` answers what the agent sees acting for a
   person: the model from its `AgentView`, its tools' own answers byte for byte (`describe_model`, `describe_entity` from
   the same AIFunctions the agent gets), the profile's ceiling, and what it does not see and why (`not-in-profile`,
   `person-cannot-read`, `masked`). For me: any person, for an agent that has a profile; for someone else: administrators.
   This is the sandbox's `Api/AgentSees.cs`, moved into the library. Only a declared agent has a view by its id; the default
   profile's view is `*` (marked `profile: "default"`), so a made-up id never answers as if it were an agent.

## Decision (E2): the staff chat, the customer kind, meta
8. **Staff chat** (design §19). `POST /agent/chat/conversations` starts one: the server fixes its audience (`staff`), the
   agent (`AgentChatOptions.StaffAgentId`) and so its profile; the client names none of them. The id is random (not
   guessable) and bound to the person: anyone else gets 404. `POST .../{id}/messages {clientMessageId, text}` runs the agent;
   a repeat of a clientMessageId answers the same messages and runs nothing (`AgentConversation.ClientMessages`). Messages are
   typed parts, projected per audience on the server: a customer never receives `step` or `change-ref`. Limits go through
   `IVetoableChatLimiter` (429 `rate-limited`).
9. **The customer kind** (`PrincipalKind.Customer`): a person outside the company. Approvals, the staff chat and MCP refuse
   it by kind (fail closed); it proposes nothing through the gate; under row scope it sees only rows a scope gives it - an
   entity without a declared scope (or one declared `AllRows`) shows a customer no row. Its chat entry
   (`MapVetoableCustomerChat`) is prepared in the projection and the conversation's audience, not mapped in v0.1.
   **Staff, positively** (review e2-chat-meta): a shop where shoppers and the back office share one sign-in must not need to
   mark every customer. When the host defines the policy `vetoable:staff`, every staff endpoint (changes and their events,
   records, audit, runs, agents, chat; `/meta` only for its staff parts) answers 403 to a signed-in user who does not meet it,
   MCP refuses such a user's token, and `AspNetCoreAuthorizer` refuses such a subject every right (propose, read, approve), so
   an agent acting for them cannot either. Without the policy, any signed-in user who is not a marked customer counts as staff,
   and Vetoable warns once at startup: "Staff endpoints accept any signed-in user. If your site has customer accounts, define
   the `vetoable:staff` policy or mark customers with `vetoable_kind=customer`." `StaffGateTests` takes every endpoint
   under `/vetoable/` (but `/meta`) by its route: each must carry its `VetoableFeature` tag and answer 403 to a non-staff user.
   **Merge requirement:** the shared stream `/vetoable/events` (E3, ADR 0017) joins this gate when E3 is rebased onto this
   stack - `VetoableStaff.PassesAsync` before the stream starts (403) and the `VetoableFeature.Events` tag; the table then
   holds it without a change to the test.
10. **`GET /meta`**: the API version, who I am (person or customer), the features mapped on this server (from endpoint
    metadata, so it cannot claim what is not mapped), and the closed rights I have. `app.MapVetoable()` maps everything the
    host registered (the agent's endpoints when the agent is registered).

## Decision (E2): the card reads as people write (sandbox review)
11. **Words people use, and nothing sensitive.** Money in a title is written with the currency's symbol from a table in the
    library ("$49.90", "€12.50"), the same in every server culture (a container with invariant globalization included); keys
    and references to other records are shown verbatim (type `text`, never a number with separators); a row the change
    creates reads "the new Refund" in effects. A sensitive key in a title is ***. People are named: `authorName`,
    `approverName` from `IVetoablePeople` if the host registers one, else the user directory's or the signed-in user's `name`
    claim, else the id.
12. **A person's data in an effect is a typed field reference (the main mechanism).** An action puts a value of a row into an
    effect's description or payload with `outbox.Field(customer, c => c.Email)`, never by copying it. The effect stores a
    reference, `{{field Customer 2 Email}}` (`{{field Refund +1 Reason}}` for a row the change creates; the key becomes the
    real one at apply, like `outbox.Ref`), never the value: the diff, the fingerprint, the audit and every list hold no
    value. Who reads it gets:
    - **a person** (the change's own answer): the value the change writes to that field, else the value as it is now,
      if that person may read that field - the entity
      (`CanReadAsync`), the row (row scope; a row the change creates: the value it writes, from the diff) and, for a
      sensitive field, the closed right `CanReadSensitiveAsync` (`Vetoable:SensitiveReaders`, or the policy
      `vetoable:sensitive` with the resource `"Entity.Field"`; only a person acting alone); else ***. Anyone else who
      reads effects (an agent, a list, a text without a reader) gets ***.
    - **the effect's handler, at delivery after apply**: the value as it is then, read in the delivering scope. A row
      that no longer exists fails the delivery (retried, then failed, like any handler error). Effects outside a change
      (the app's own path) carry the value at once: no person reads them.
    A reference the app did not make through `outbox.Field` - the literal text `{{field` in an effect written in a run, or
    in a key an `outbox.Ref` shows - is refused: a value an agent typed (a reason, a name) can never make the handler read
    another record's field.
13. **People never see an effect's payload.** It is for the handler only. People get the effect's kind and its text:
    `{kind, text}`; lists carry the kind as the text.
14. **A safety net under the field references.** The text people read (effects and summary) is also masked by value: the
    values of sensitive fields of the rows the change touches and of the records they refer to (two steps,
    `ISensitiveValues`) are replaced by ***, before the field references a person may read are filled in. That needs reads,
    so only the change's own answer carries effect texts; lists carry each effect's kind. The summary is in lists too
    (rehearsal 14.12.2026: a list row picked a raw diff value instead), masked the same way: a list reads the sensitive
    values only for a change that has a summary or a reason. A window shows the summary or nothing, never a value of the diff.
    Written limits of the safety net - it is a deny-list and cannot be complete: a record three or more steps away is not
    read; a value the app changes (cut, reformatted, upper-cased, joined with other text, hashed) is not recognised;
    a value computed from sensitive fields (initials, a domain, a total) is not either; values shorter than 3 characters
    are not masked; an ordinary word that happens to equal a sensitive value is masked too (a false positive).
    **Guidance: put values in effects with `outbox.Field`; otherwise only the safety net protects them.**
15. **One rule for a field's value in anything people read.** `PersonFieldPolicy` decides, for one person, whether a
    field's value is shown: the person may read the entity (`CanReadAsync`) and, if the field is sensitive - the field
    itself, a key with a sensitive key field, or a foreign key to such a key - holds `CanReadSensitiveAsync` for it. The
    card's changes (`before`, `after`, `now`; `type` reads `masked`), a change's key and title, record history (which
    shows the same card), and the effects' field references (§12, with the row scope on top) all ask it; nothing else
    shows a field's value. The audit log and the event stream carry no field values (counts, versions, statuses, people's
    reasons). A test walks every person-facing endpoint that returns a change and looks for the sensitive values, with
    and without the right. The Blazor component asks the same rule (it reads no `now`).
    An action's arguments reach people only as what the action wrote - diff fields, under this rule - and a title uses
    only typed money arguments (`[Money]`). The one exception is the summary (§5): the first free-text argument, on the
    change's own answer only, through the safety net (§14).
16. **Free text people read goes through the safety net (§14).** Besides effects and the summary: the change's `reason`
    (the app's refusal, "Customer … has no credit"), each decision's typed `reason`, the `reason` in the event stream, and
    the payloads of audit entries for a person who is not an auditor (on its own or in record history). A list reads the
    rows around a change for this only when the change has a reason. An auditor reads the log as written; a masked
    entry keeps the stored entry's hash and says `masked: true`: a client can recompute the hash only of an entry with
    `masked: false`; for a masked one it trusts the server's `/audit/verify`, which checks the stored chain.

## Decision (E4): the windows ship with the library
17. **`app.MapVetoableUi()`** serves the windows' bundle (`@vetoable/elements`, one ES module) from inside
    `Vetoable.AspNetCore`, so a .NET host needs no npm and always gets the windows of its API's version (design §9, §12).
    `/vetoable/ui/{hash}/vetoable-elements.js` is immutable (the hash is the bundle's SHA-256), `/vetoable/ui/vetoable-elements.js`
    revalidates by `ETag`; `VetoableUi.ScriptTag()` writes the `<script type="module">` with a `sha384` integrity. The
    bundle is public (no data, no secret), so it is outside the staff gate and outside `openapi/vetoable.json`, and it is not
    part of `MapVetoable()`. It runs under `script-src 'self'; style-src 'self'`: no inline script, no `eval`, styles as
    constructable stylesheets. The copy in `src/Vetoable.AspNetCore/ui/` is the build of `web/`; a test fails when they differ.
    React and Blazor get thin wrappers that render the tags and turn their events into callbacks, with no logic of their own
    (reference: `docs/reference/windows.md`).

## Decision (QA pass 6): people's words everywhere
18. **What people read is the server's words, never a developer's.**
    - *Take back.* A change says whether it can really be taken back: `canTakeBack` is true only with the right
      (`canRevert`) and a way back - the action's declared undo, or a database revert of a change that sent no messages
      (the same rule the revert planner applies, `IRevertPlanner.CannotTakeBack`). Someone with the right who cannot take
      it back gets `noTakeBack`, a `ServerText`: `messages-sent` ("The customer was already emailed; this can't be taken
      back automatically.") or `not-set-up`. A take-back refused anyway answers in the same words; "declare Undo" is for
      developers (the planner's exception, the docs), never in a problem a person reads.
    - *Names.* The chain of §11 (`IVetoablePeople`, the name claim, the id) names people in the audit
      (`actorName`, `actorAgent`, not part of the hash), the agent's runs (`actingForName`) and its view (`actingForName`).
      An agent is named by its profile's display name (vetoable.json `agents.<id>.name`, "Northwind Assistant"; without
      one, a name made from its id, "Assistant"): `authorAgent`, `actorAgent`, `agentName`. Windows show it as it is
      and add no word ("through Northwind Assistant", never "the assistant assistant"); the id stays in `authorAgentId`.
    - *Records.* A changed row carries `entityLabel` ("OrderLine" reads "Order line"); titles use it too. A key and a
      reference to another record are typed `text`, a reference also when the model has no navigation for it: a field
      named after an entity of the model and `Id` (`OrderId` when `Order` exists).
    - *A row the change creates* reads "the new refund" (its label, lower case), never "the new Refund"; an app writes
      its effect text so it reads in both states (the sample: "refund of $49.90 for order 10249"; the email names the
      refund's number).
    - *Problems.* A problem's `detail` is a sentence; it never starts with a status code. Codes are for programs
      (`status`, `code`); a window that shows a refusal shows the detail alone.
19. **What the system decided is not a person's reason.** A change carries `statusReason`, a `ServerText` for outcomes
    the system decided: `data-changed` (stale: the data moved while it waited - "The data changed while this waited, so
    nothing was applied. Ask for it again to apply it to the data as it is now."), `code-changed`, `expired`, `too-old`,
    `no-permission`, `refused` (the app's own words, through the safety net), `gave-up`, `retrying`, `being-applied` (only on the answer to an apply that found another runner applying it, ADR 0032), `taken-back`,
    `in-force-again`. A rejection has no `statusReason`: what the rejecter typed is in `decisions[].reason`. Windows label
    only people's words as "Reason given". The stored texts are the same sentences (`StatusReasons`), so the audit and the
    event stream say the same; the old stale text ("since approval") was wrong - the data moves before an approval as
    often as after it.

## Decision (F2): a ready-made console - `app.MapVetoableConsole()`
20. **One line gives a customer's app its Vetoable section**:
    `app.MapVetoableConsole(string path = "/vetoable", Action<VetoableConsoleOptions>? configure = null)` serves one static
    page at `path` built from the windows - Approvals (`<vetoable-inbox>`), Log (`<vetoable-audit>`, with Check the whole
    log), Assistant activity (`<vetoable-agent-runs>`), What the assistant sees (`<vetoable-agents>`), Chat
    (`<vetoable-chat>`) - in one `<vetoable-console>` with a left navigation (tabs on a phone) and hash routes. A section
    shows only when `/meta` says its feature is mapped and the person may use it (Log: `can.readAudit`); Chat never in a
    read-only console.
    - **Who may open it.** The safe default opens only for a developer on their own machine (Development, a request
      to localhost without a proxy's forwarding header; behind a same-host proxy, sidecar or tunnel a request is loopback
      too, so loopback alone is not enough) until the host says who: `options.Authorization` (a policy name or a predicate), or the `vetoable:staff`
      policy when it exists - then the page needs a signed-in user (401 challenge otherwise) who meets it (a 403 page
      otherwise). A host with nothing to challenge with (no authentication services at all, or no scheme registered - a new
      `webapi`, or a development-only sign-in outside Development) answers a 401 page that says the app has no sign-in;
      a host with schemes but no default one to challenge with (several registered, none named) answers a 401 page that
      says the app has a sign-in and which line names the scheme;
      the page never answers 500 for a missing sign-in. Anyone else gets a 403 page that says how to configure it. `options.AllowAnonymous` is the host's
      explicit choice, warned at startup: it opens the page, not the data.
    - **Read-only** (`options.ReadOnly`, for auditors) is the console's view: its windows show no write button. It is not
      a permission - the server decides by a person's rights, as everywhere; a read-only person should have no approval
      rights in the host's authorizer. (A header a page sends could not be trusted to restrict anything.)
    - **The host's look**: no brand by default (the windows' host-blend, ADR §17), the system font and light, or the
      host's own stylesheets (`options.Stylesheets`) and `options.ColorScheme`. `options.Title` and `options.AppPath` (a
      back-to-the-app link).
    - **Strict and self-contained**: no inline script or style, the bundle by its integrity (it maps `MapVetoableUi()`
      when the host has not), a `Content-Security-Policy` of `'self'` only, no request leaves the app; the page is not
      cached and not in the API's document.

## Decision (F3): the bell - `<vetoable-bell>`
21. **A back-office header shows what waits for this person** with one tag: `<vetoable-bell href="/vetoable">` - a bell
    and the number of changes waiting for *this* person's decision (`view=waiting-for-me`, read as a count; "9+" past
    nine; no number at zero), live through the event stream (polling without it). A click opens a small popover with
    the latest five waiting - title and age - and "All approvals →" to `href` (the console's path by default). A
    change in it opens as every link to a change does: `vetoable-open`, else in place. Accessible: a button whose
    label says it ("3 changes wait for you"), the popover takes the focus and gives it back, Escape and a click outside
    close it. Nothing is drawn for someone who is not staff or when changes are not mapped (`/meta`). The host's look,
    like every window; React and Blazor wrap it too.

## Decision (14.12.2026, the founder; L and W): the assistant in the app - `<vetoable-assistant>`
22. **The assistant in the app is a shell around the chat**, a tag of its own because the shell has its own behaviour - a
    ✦ launcher at the bottom right of the host's page and a 400 px panel over it - while `<vetoable-chat>` stays the one
    chat and stays embeddable. The host places the tag itself: the one deliberate exception to "nothing fixed over the
    page" (`--vt-assistant-width`, `--vt-assistant-inset`, `--vt-layer`). The panel is a dialog without `aria-modal`
    (the page stays live): focus goes in on opening, Escape closes, focus returns to the launcher; full screen on a
    phone. **One current conversation per person, shared with the console**: the person's newest on the server, else
    this tab's (only when the server has no list: 404). The list is `GET /vetoable/agents/chat/conversations` - the
    signed-in person's own, newest first, staff only (403 otherwise); nobody lists another person's conversations, an
    operator included (runs are the operator's view); it is also the console's earlier conversations. A dot on the
    launcher says an answer or a decision on one of this thread's suggestions came while it was closed; what is read is
    kept in the browser. **Staff only**, by `/meta`, like the bell; nothing at all is drawn otherwise. It decides
    nothing: the cards inside are the same cards, with their buttons only for those who may approve, and "Open in Inbox
    ↗" to the console.

