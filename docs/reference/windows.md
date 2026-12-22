# The windows: one script tag, or a thin wrapper

Vetoable's windows are standard web components (Lit, shadow DOM) over one data client and the HTTP API. A .NET host serves
them itself; React and Blazor get thin wrappers; Angular, Vue and plain HTML use the tags directly (design: embeddable
windows, §3, §9).

**In v0.1:** the console (`MapVetoableConsole()`), `<vetoable-bell>`, `<vetoable-inbox>` and `<vetoable-assistant>`. Start
there. Everything marked **Preview** below works and is tested, but its tag, attributes and events may still change before
1.0: `<vetoable-change>`, `<vetoable-record-badge>`, `<vetoable-record-history>`, `<vetoable-chat>` on its own,
`<vetoable-audit>`, `<vetoable-agent-runs>` (and `<vetoable-agent-run>`), `<vetoable-agents>`, `<vetoable-review-record>`, `<vetoable-settings>`. The console already holds the
ones people need.

**What is tested, and where.** This page describes two kinds of things. What the server does (the bundle's routes and
headers, the script tag, the console's page and who may open it) is run by .NET tests that read this page: the two C#
snippets are compiled, and every tag, event, CSS token, `Map*` method, console option and Blazor or React component named
here is checked to exist under that name. What a window does in a browser (what it draws, its keys, its folds, its
colours) is tested by the browser tests of the web packages (`web/packages/*/test`) and of the console
(`tests/Vetoable.E2E.Tests`); those tests are not driven by this page, so its sentences about behaviour in a browser can lag
behind the windows. The Razor, React, YARP and HTML blocks below are not compiled from this page.

## Serve the windows: `MapVetoableUi()`

`MapVetoableConsole()` serves the bundle itself. Without the console:

<!-- snippet: samples/Examples.Tests/WindowsPageTests.cs#ui -->
```csharp
app.MapVetoable();     // the API and the event stream
app.MapVetoableUi();   // /vetoable/ui/* - the windows' bundle, the same version as the API
```

> **Preview: the separate `Map*` methods.** `MapVetoable()` maps the whole API and is the one to use. The methods it calls
> (`MapVetoableChangeSets`, `MapVetoableRecords`, `MapVetoableAudit`, `MapVetoableAgents`, `MapVetoableAgentRuns`,
> `MapVetoableAgentChat`, `MapVetoableEvents`, `MapVetoableMeta`) are for hosts that map parts of it; they may change before 1.0.

| Path | Answer | Cache |
|---|---|---|
| `GET /vetoable/ui/{hash}/vetoable-elements.js` | the bundle (ES module) | `public, max-age=31536000, immutable` |
| `GET /vetoable/ui/vetoable-elements.js` | the same bytes | `no-cache` (revalidates by `ETag`) |

- `{hash}` is the first 16 hex digits of the bundle's SHA-256: a new bundle is a new path, so the long cache is safe.
- Every answer carries `ETag`, `Content-Type: text/javascript; charset=utf-8`, `X-Content-Type-Options: nosniff` and
  `Access-Control-Allow-Origin: *` (a public file: a page on another origin can load it with `crossorigin` and its
  integrity); `If-None-Match` gets `304`. Any other path under `/vetoable/ui/` is `404`.
- The bundle is public: it holds no data and no secret. Every window reads its data through the API, as the person.
  These two routes are the only public ones under `/vetoable/` besides `/meta`: with the `vetoable:staff` policy, anything
  else mapped there - under `/vetoable/ui/` too - is a staff endpoint and the staff gate's tests hold it.
- The bundle ships inside `Vetoable.AspNetCore` (an embedded resource): no npm, no static files to copy.
- `MapVetoableUi()` is not part of `MapVetoable()` and is not in `openapi/vetoable.json`: it serves a file, not the API.

### The script tag

```cshtml
@* Razor Pages / MVC: in the layout's <head> *@
@Html.Raw(Vetoable.AspNetCore.VetoableUi.ScriptTag())
```

renders, with the path and the hash of this version:

```html
<script type="module" src="/vetoable/ui/1f2e3d4c5b6a7980/vetoable-elements.js"
        integrity="sha384-…" crossorigin="anonymous"></script>
```

`VetoableUi.Path` and `VetoableUi.Integrity` give the two values for a page that writes its own tag. Blazor:
`<VetoableUiScript />` in `App.razor`'s `<head>` (see below).

### A separate API behind the web app (proxy and SSE)

When Vetoable runs in an API (say `catalog-api`) and the pages come from another app, let the web app forward
`/vetoable/*` to the API, so the windows stay same-origin (the app's cookie, the `X-Vetoable-Request` header, no CORS):

```csharp
// WebApp/Program.cs - with the Yarp.ReverseProxy package (builder.Services.AddHttpForwarder())
app.MapForwarder("/vetoable/{**rest}", "http://catalog-api", new ForwarderRequestConfig
{
    ActivityTimeout = TimeSpan.FromMinutes(35),   // the event stream lives up to 30 minutes, with a ping every 15 s
});
```

The page loads the bundle through the same path (`/vetoable/ui/{hash}/vetoable-elements.js`, from the API's
`MapVetoableUi()`), and the tags keep `base-url="/vetoable"`. For `GET /vetoable/events` the proxy must stream: no response
buffering or compression in between (a forwarder streams by default; set `X-Accel-Buffering: no` or the equivalent on
nginx and other proxies), an idle timeout longer than the 15 s ping, and `Last-Event-ID` passed through. The API trusts
the user the web app forwards (its cookie or a token); the windows send nothing else. The module may be loaded before or
after the tags - a `<vetoable-root>` already in the page is upgraded first.

### Content Security Policy

The windows run under a strict policy: `script-src 'self'; style-src 'self'` (or a nonce/hash policy) is enough.

- No inline script anywhere: the page loads one module file; the windows create no `<script>` and never `eval`.
- No inline styles: each window's CSS is a constructable stylesheet in its shadow root, which `style-src` does not block.
- `connect-src` must allow the API's origin (the same origin by default) for requests and the event stream.

## Use the tags

### An approvals page: one tag is enough

```html
<vetoable-inbox></vetoable-inbox>
```

That is the whole page: the suggestions waiting for this person's decision, and the chosen one beside them on a wide
screen (it stays in view while the list scrolls) or, on a phone, the list and then the change with Back. Don't add a
`<vetoable-change>` next to it - the inbox already shows the chosen change, and the page would show it twice. A host
that shows the change elsewhere (its own page, a drawer) sets `detail="none"`: the inbox is then only the list, and a
choice fires `vetoable-open {changeId}` for the host to open it (call `preventDefault()` when you navigate).
`web/demo/approvals.html` is that page in a plain host.

Pass a reason when an agent or your code proposes a change - its free-text argument becomes the card's first line, the
answer to "why is this asked for?". Without one the approver reads "No reason given", and the windows say so once in
the browser console.

### Every tag

All but the inbox are **Preview** here (see the top of this page); the console uses them for you.

```html
<vetoable-root base-url="/vetoable">            <!-- optional; defaults: /vetoable, the app's cookie -->
  <vetoable-inbox></vetoable-inbox>             <!-- or a single change: -->
  <vetoable-change change-id="3f2b8c1e-…"></vetoable-change>
  <vetoable-record-badge entity="Order" key="10249"></vetoable-record-badge>
  <vetoable-record-history entity="Order" key="10249"></vetoable-record-history>
  <vetoable-audit></vetoable-audit>
  <vetoable-agent-runs mine></vetoable-agent-runs>
  <vetoable-agent-run run-id="…"></vetoable-agent-run>
  <vetoable-agents></vetoable-agents>
  <vetoable-review-record days="30"></vetoable-review-record>
  <vetoable-settings></vetoable-settings>
  <vetoable-chat></vetoable-chat>
</vetoable-root>
```

Events (`CustomEvent`, `bubbles`, `composed`):

| Event | `detail` | Cancelable |
|---|---|---|
| `vetoable-open` | `{changeId}` (the badge adds `entity`, `key`) | yes: call `preventDefault()` to navigate instead. Not cancelled, the list opens it inline and every other link (badge, history, audit, a run's proposals) in `<vetoable-change-dialog>` next to the window, so a link never does nothing |
| `vetoable-open-run` | `{runId}` | yes |
| `vetoable-open-mine` | `{}` (the inbox's link "See them in Asked by you", shown when nothing waits for this person but their own suggestions wait for others) | yes: the host shows that list; the console goes to its "Asked by you" tab |
| `vetoable-decided` | `{changeId, action, status, version, newChangeId?}` | no |
| `vetoable-conversation` | `{conversationId}` | no |
| `vetoable-message-sent` | `{conversationId, clientMessageId}` | no |
| `vetoable-error` | `{code, status, traceId}` | no |
| `vetoable-chat-update` | `{conversationId, answers, changeIds}` (after each turn of the chat, for a shell around it such as `<vetoable-assistant>`) | no |

### The rows that only get their last-edited time updated

Every row a change writes is in the card. Rows whose only changes are fields the app stamps on every save (a last-edited time, a person) that stay set
come with `stampedOnly: true`, and the rows of an entity a package marked technical with `isTechnical: true` ([ADR 0026](../adr/0026-free-core-and-pro.md) point 28; the same fold, its own count line: "2 more Gate records are kept by the system"), ([ADR 0028](../adr/0028-fields-the-app-stamps-on-every-save.md) §3). `<vetoable-change>` and
`<vetoable-record-history>` fold them into **one line per entity type**, below the other rows: a button with the count in its text ("3 more Order
records only get their last-edited time or person updated") and `aria-expanded`, which opens the rows. They show `(set when applied)`, never a
value. A row where a stamp goes from empty to set (or back) is a change - a deletion, a restore - and is never folded. The part names are
`stamped-fold` (the group), `stamped-toggle` (the button) and `stamped-rows`. A field a package marked technical comes with `isTechnical: true` on the field: the card keeps it in the diff, folds it by default under a line "2 technical fields" (`tech-fields`, button `tech-toggle`, rows `data-tech`), and an approver can open it.

### Settings (`<vetoable-settings>`)

**Preview.** The console's Admin section "Settings" (`#/admin/settings`), also a tag of its own (Blazor: `<VetoableSettings />`). It
shows every setting in force in one place and changes none ([ADR 0030](../adr/0030-settings-in-one-place.md), step 1). It reads
`GET /vetoable/settings` once.

- **Who sees it.** Only a person who `/meta` says `can.viewSettings` (`CanViewSettingsAsync`, closed by default; the built-in
  lists read `Vetoable:SettingsViewers`, the policy is `vetoable:settings`, and a person who may administer sees it too). The
  section is not drawn for anyone else, and the server answers 403. Map it with `MapVetoable()` (or `MapVetoableSettings()`).
- **Needs attention**, first: what the startup checks found, as the log says it: warnings, then advice, then notes; "Nothing
  needs attention." when there is none.
- **A filter box**, "Find a setting": only the settings that hold every word typed (in the label, the value, an entry of a list
  or the title above) stay, their groups open, and a line says how many match. The `filter` attribute sets the words.
- **Groups that fold**, folded until a person opens one ("Needs attention" is always open), in this order: Who approves · Who can see what · Agents · Data shown on cards · Guards · Background
  work · Console and API · Versions. Inside a group, one block per action, entity, assistant profile or console.
- **A setting** shows its label, its value (a list as chips, at most 20, then "and 7 more"; a person as "Nora Lind (nora)" when the host gives names), where it comes from ("From the
  app's code", "an attribute in the app's code", "vetoable.json", "the app's configuration", "the app's policy", "Vetoable's
  default", "fixed in this version") and, quietly, **"protects approvals"** when changing it could let something be applied
  with less approval or be seen more widely. The page says once that those are set in the app's code or configuration.
- **Nothing to edit.** No button, no field but the filter. A rule written as code (a row rule, your own authorizer or approval
  policy) reads "set in code"; the page never runs it. No connection string, key or token is ever sent to it.
- Part names: `settings`, `attention` (`attention-item`, `attention-none`), `find`, `count`, `group`, `section`, `item`
  (`value`, `values`, `more`, `source`, `protects`), `protects-about`. Light and dark from the `--vt-*` tokens; on a phone a
  label sits above its value.

### How the assistant is doing (`<vetoable-review-record>`)

**Preview.** The console's Admin section "How the assistant is doing" (`#/admin/review`), also a tag of its own. It answers
"which things does the assistant do well, and which do people keep saying no to?" from what people already decided; it
changes nothing (ADR 0024, step 1). It reads `GET /vetoable/review-record`.

- **Who sees it.** Only a person who `/meta` says `can.viewReviewRecord` (`CanViewReviewRecordAsync`, closed by default; the
  built-in lists read `Vetoable:ReviewRecordViewers`). The section is not drawn for anyone else, and the server answers 403.
- **A window.** A selector, "Last 7 days · Last 30 days · Last 90 days" (30 selected), counts the suggestions made in that
  time. The tag's `days` attribute sets the start (7, 30 or 90).
- **A table, one row per action** (the action in people's words; the assistant's name too when more than one assistant made
  suggestions). The columns, in this order, with these words:

  | Column | Shows |
  |---|---|
  | **Decided** | how many suggestions of this action have an outcome, and "N waiting" under it when some still wait |
  | **Right first time** | a bar and a percentage: applied and not taken back, out of decided. Under 10 decided: the count only ("4 of 7"), no bar, no percentage |
  | **Taken back** | applied, then taken back by a person (a count; the strongest sign it was wrong) |
  | **Redone by a person** | rejected, then a person made the same kind of change to the same records themselves within 7 days (a count) |
  | **Reasons** | a button "Why people said no (3)" in a cell of its own; it opens the list in a row under the action |

- **Reasons.** In the last column a button "Why people said no (3)" opens, in a row under the action, the reasons people gave when they rejected, newest first:
  who, when, the suggestion in one line and the reason. Only suggestions the viewer may see are listed; the count in the
  button is of the listed ones. More than 20: "Showing the 20 newest." A reason that is empty after masking reads "No reason given".
- **Nothing to show.** No suggestions in the window: "The assistant has made no suggestions in this time." The window
  selector stays.
- **No git words.** The page says suggestion, rejected, taken back; never change set, revert, commit or merge.
- **Parts:** `table`, `row`, `bar`, `count`, `reasons-toggle`, `reasons`, `reason`, `window`, `empty`.

### Questions about a suggestion

Staff see a quiet line under the decision row of the full `<vetoable-change>` card: "Ask the assistant about this" (or
"Questions (2)" once there are some). It opens the thread and a box; the built-in assistant answers in a read-only
explain mode with the asker's rights (ADR 0023). Nothing is drawn unless `/vetoable/meta` says `features.ask` and the
person is staff. The compact card (chat, assistant) has only the link "Ask about this" that opens the full card. An answer
is plain text under "Assistant's explanation" with its facts as chips: no link, no image, no HTML or markdown, and no
button inside it - Approve and Reject exist only in the decision row. After a decision the box goes and the thread says
"Decided - questions are closed". Parts: `questions`, `questions-toggle`, `question`, `question-answer`, `question-form`,
`question-send`, `question-error`, `ask-link`.

### Look and keys

The windows follow the visual spec (v2): CSS custom properties on any ancestor style them; `::part(...)` styles the
rest. Light or dark follows the page's `color-scheme`, not the visitor's OS: a page that declares nothing gets light
windows, `color-scheme: dark` dark ones, `light dark` follows the OS as the page does; `theme="light|dark"` on a window
overrides it. Money without a currency of its own uses
`currency="EUR"` on any ancestor.

| Token | Default | What it is for |
|---|---|---|
| `--vt-font` | the host's font (inherited) | the interface and people |
| `--vt-font-voice` | the host's font (inherited) | titles and what the AI writes |
| `--vt-mono` | `ui-monospace, "SF Mono", …` | tools, values, keys, time |
| `--vt-text-md` | the host's size (inherited) | the base; the scale is ×0.8 (xs) · ×0.9 (sm) · ×1 · ×1.167 (voice) · ×1.467 (title) · ×1.133 (row) · ×1.333 (empty); each step can be set (`--vt-text-xs` …) |
| `--vt-space`, `--vt-radius-card`/`-block`/`-chip`/`-code`, `--vt-shadow` | 4px; 18 / 12 / 999 / 6 px | rhythm and shape |
| `--vt-bg`, `--vt-surface`, `--vt-soft`, `--vt-line`, `--vt-ink`, `--vt-muted` | graphite: white and greys (dark `#111214`, surface `#191b1e`) | surfaces and text |
| `--vt-accent`, `--vt-on-accent` | the host's ink on its surface (neutral); magenta `#b0106a` (dark `#ff6bbd`) only on the ✦ AI mark | actions (Approve), links, focus, the chosen row, stage icons; set it and the ✦ takes it too |
| `--vt-voice-bg` | `#fbe9f3` (dark `#3a1c2e`) | the AI's mark, waiting, empty states |
| `--vt-emerald`, `--vt-emerald-soft` | `#0b7a50` on `#e2f4eb` (dark `#3fd99a` on `#143326`) | a person's decision and the result: approved/applied, ✓, the diff's "after" (`--vt-add` is its old name) |
| `--vt-danger` | `#b42329` (dark `#ff7d7d`) | only removed values, Reject, errors and a rule's refusal |
| `--vt-warn`, `--vt-warn-soft` | `#875800` on `#fbf0d9` (dark `#f0c46a` on `#33291a`) | only `***`, hidden, out of date, stale |

**They blend into the page by default.** Without tokens the windows take the host's font and size, neutral greys, and
the host's ink for actions, links and focus - our magenta only on the small ✦ AI mark; the host's `--vt-accent` takes
both. The Vetoable look (Archivo for people, a serif for titles and the
AI) is a host's choice: the windows never fetch a font, so a host that wants it loads the faces itself (self-hosted,
under its own CSP) and points the tokens at them - `--vt-font: Archivo, system-ui, sans-serif; --vt-font-voice:
Fraunces, Georgia, serif` - as the sandbox does. Without a serif the three voices still differ: titles by weight and
size, the AI's words by size and its ✦ mark, tools and values in monospace. Nothing in the windows is fixed over the
page.

**Keys** (shown in the buttons only where there is a keyboard): in a card with the focus, `A` pressed twice approves -
the first arms it ("Press A again to approve $49.90", said to screen readers too), the second within 2 s writes; any other
key, the focus leaving the card, 2 s, or a new version of the change disarm it, and a key held down never counts. `R` opens
Reject's reason step. In lists and journals `J`/`K` move and `Enter` opens; `/` goes to the audit search. Keys never act
while typing in a field. The second `A` writes only through the gesture guard: a trusted key press of that button's own
key, not held down, without Ctrl/Alt/Cmd, in the card that has the focus. A click on Approve is one click.

### The assistant in your app

```html
<vetoable-assistant></vetoable-assistant>
```

A ✦ button and a 400 px panel with the assistant's chat (ADR 0016 §22). Put the tag in the layout of your staff pages. A person has one current conversation, shared with the console's
Assistant section; their earlier conversations are theirs alone. It draws nothing for someone who is not staff. Needs the
built-in assistant (`AddVetoableAgent()`).

The panel leaves your header free: it starts 64 px below the top of the window, so a bell or an account menu there stays
visible and clickable. Set the CSS custom properties on the tag (or any ancestor) to fit your layout:

| Property | Default | What it moves |
|---|---|---|
| `--vt-assistant-top` | `64px` | the panel's top edge (your header's height; `0px` for a full-height panel) |
| `--vt-assistant-width` | `400px` | the panel's width |
| `--vt-assistant-inset` | `20px` | the ✦ button's distance from the bottom-right corner |
| `--vt-layer` | `1000` | the z-index of the button and the panel |

```css
vetoable-assistant { --vt-assistant-top: 72px; }
```

On a phone (520 px wide or less) the panel takes the whole screen, with a Close at its top.

Page transitions: if your pages use `@view-transition { navigation: auto }`, the browser covers the page with a snapshot
for the length of the transition and every click lands on `<html>`. The ✦ button takes a click there that is over it, so
the first click right after a navigation opens the assistant; other clicks on the page are yours as before.

### The bell in your header

```html
<vetoable-bell href="/vetoable"></vetoable-bell>
```

A bell with the number of changes waiting for this person's decision (live; "9+" past nine; no number at zero). A click
shows the latest five - title and age - and "All approvals →" to `href` (default `/vetoable`, the console). It draws
nothing for someone who is not staff, or when changes are not mapped. `@vetoable/react` has `<VetoableBell>`,
`Vetoable.Blazor` has `<VetoableBell Href="…" />`.

## A ready-made console: `MapVetoableConsole()`

One line gives your app a Vetoable section:

<!-- snippet: samples/Examples.Tests/WindowsPageTests.cs#console -->
```csharp
app.MapVetoable();
app.MapVetoableConsole();                       // → /vetoable: Inbox, Assistant, History, Admin
app.MapVetoableConsole("/admin/approvals", o =>
{
    o.Authorization = "Approvers";              // a policy name (or o.AuthorizeWith = http => …)
    o.Title = "Northwind approvals";            // the heading and the tab's title
    o.AppPath = "/";                            // "Back to the app"
    o.ReadOnly = false;                         // true for auditors: no write buttons (a view; rights decide)
    o.Stylesheets.Add("/css/site.css");         // your look; otherwise the system font, light
});
```

- **Who may open it.** Until you configure it, the console opens **only for a developer on their own machine** - the
  Development environment, `http://localhost`, no proxy's forwarding header - and shows everyone else (production,
  anything behind a reverse proxy, sidecar or tunnel) a 403 page saying how to configure it. It opens to others when you
  set `Authorization` / `AuthorizeWith`, or define the `vetoable:staff` policy: then it needs a signed-in user who meets
  it. `AllowAnonymous` is yours to set, explicitly, and warned at startup: it opens the page, not the data - every
  window still reads through the API with the person's rights.
- **What it shows.** Inbox (Waiting for you · Asked by you · Done), Assistant, History, and Admin (What the assistant
  sees, Assistant activity, How the assistant is doing, Log integrity & export). Each section only when `/meta` says it is mapped and the person may use
  it; who sees what is in [Who can do what](../who-can-do-what.md);
  the windows inside are the same as on your pages, in your page's font and colours.
- **Read-only.** `ReadOnly = true` hides every write button. It is a view, not a permission: what a person may do is
  decided by their rights, so give read-only people (auditors) no approval rights in your authorizer.
- **Strict.** One static page: no inline script or style, the bundle by its integrity, `Content-Security-Policy:
  default-src 'self'`, nothing fetched from elsewhere, never cached.

## React: `@vetoable/react`

`VetoableChange` and `VetoableRecordBadge` below are Preview, like their tags.

```tsx
import { VetoableInbox, VetoableChange, VetoableRecordBadge } from '@vetoable/react';

<VetoableInbox onOpen={(d, e) => { e.preventDefault(); navigate(`/changes/${d.changeId}`); }} />
<VetoableChange changeId={id} onDecided={(d) => toast(d.status)} />
<VetoableRecordBadge entity="Order" recordKey={order.id} />
```

Each component renders its tag, passes its props as the tag's attributes and turns the tag's events into callbacks
(`onOpen(detail, event)`). Nothing else: the windows do the work. React 18 and 19.

## Blazor: `Vetoable.Blazor`

`VetoableChange` and `VetoableRecordBadge` below are Preview, like their tags.

```razor
@* App.razor, in <head>: *@
<VetoableUiScript />

<VetoableInbox OnOpen="Open" HandleOpen="true" />
<VetoableChange ChangeId="@id" OnDecided="Reload" />
<VetoableRecordBadge Entity="Order" Key="@order.Id.ToString()" />
```

Each component renders its tag; its events arrive as `EventCallback<T>` through a JS initializer that the package ships
(`Vetoable.Blazor.lib.module.js`, loaded by Blazor itself: a file, not an inline script). With `HandleOpen="true"`, an
`OnOpen` handler replaces the window's own opening (the event's default is prevented). Works in Server, WebAssembly and
static rendering with interactivity. The older in-process `<VetoableApprovals />` is obsolete: use `<VetoableInbox />`,
which uses the same API as every other host.
