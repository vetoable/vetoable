# Vetoable public sandbox

A website where anyone can try Vetoable in two minutes, no sign-up: a wholesale shop (Northwind Supply) with an AI
assistant in its support chat. The assistant proposes a refund, a person approves it in a ready-made approval card, and
only what was approved is applied, with an email and a hash-chained audit trail. Then "Try to break it": prompt injection,
approving your own change, data that moves while a change waits, editing the audit log, asking for a customer's email.

What runs here is the real library: `AddVetoable<OpsContext>()`, its HTTP endpoints for decisions (`/vetoable/changesets`),
its dry runs, approvals, audit chain and agent tools. The assistant is a scripted stand-in model (no API key, no network).

## Parts

| Folder | What it is |
|---|---|
| `samples/NorthwindOps.Shop` | The shop: domain, services (`RefundService`), seed, `vetoable.json`, the approval policy, the scripted assistant (`DemoChatClient`, `ChatScript`) |
| `samples/Vetoable.Sandbox` | The host: one in-memory shop per visitor ("cell"), the `/sandbox/*` API, identity, limits, the stream |
| `samples/Vetoable.Sandbox/web` | The React 19 + TypeScript front end, built into the image's `wwwroot` |

## Run it

```sh
# the image, from the repository root
docker build -f samples/Vetoable.Sandbox/Dockerfile -t vetoable-sandbox .
docker run --rm -p 8080:8080 vetoable-sandbox            # http://localhost:8080

# or the host from source (needs Sandbox:Enabled=true; Development has it)
dotnet run --project samples/Vetoable.Sandbox            # then, in web/: npm ci && npm run dev
```

Front end (`samples/Vetoable.Sandbox/web`, Node 22):

| Command | What |
|---|---|
| `npm run dev` | Vite, proxying `/sandbox` and `/vetoable` to `VITE_PROXY_TARGET` (default http://localhost:5080) |
| `npm run dev:mock` | Vite with the in-browser mock (`?mock=1` works in dev and test builds only, never in production) |
| `npm run test:coverage` | Vitest with the coverage gate (≥ 80%; `main.tsx` and the mock, `api/mock*`, not counted) |
| `npm run build` / `npm run scan` | Production build / check the bundle for words that must not reach the screen |
| `npm run e2e` | Playwright against the mock build (4 viewports) |
| `npm run e2e:live` | Playwright against a host on :5080 |
| `E2E_BASE_URL=http://127.0.0.1:8080 npx playwright test` | Playwright against a running image (what CI does): story and break-it on a laptop, the story on a phone |
| `node scripts/record-video.mjs http://127.0.0.1:8080 ./video` | Records the story as a clean captioned video (1280×720, sandbox frame hidden) against a running sandbox; prints the file path |

## The story: one source of truth (design note)

Three rounds of QA found bugs in the same mechanism (N3, then T1-T3): the story kept its own progress (complaint id, mode,
scene) in localStorage and could fast-forward with `?scene=N` by filing a complaint and approving as Nora. Two truths
disagreed, and a link could move money. The rework:

- **The cell's server state is the only truth.** The story's complaint is the vase complaint on order 10249 (sent through
  the shop chat, so its refund is always for the vase line); its change and that change's status are read from
  `/sandbox/state`. `deriveTruth(data)` (web/src/story/machine.ts) turns that into a stage - fresh, sent, proposed,
  applied, closed - and from it the furthest scene that can be shown (1, 1, 3, 5, 3) and the scene to resume at.
- **A tab keeps only a cursor.** "Which of the scenes I may see am I viewing" (Back, Next, the dots), whether Verify passed
  in this tab, and story or free play (sessionStorage, per tab). The scene shown is the cursor clamped to the furthest
  scene, so a tab can never show a scene the data has not reached, and a reset clamps every tab back to scene 1.
- **Nothing acts on anyone's behalf.** The only request the story makes by itself is the scene-1 message, typed in view
  and sent by the chat, in a tab that is visible, on a sandbox with no refunds on that order. Approvals are the visitor's
  clicks. `?scene=N` and `?scene=free` work in dev and test builds only and only open views (clamped like any cursor).
  A sandbox that already has refunds on the story's order offers "Start the story on a fresh sandbox" instead.
- **Writes need a person, by construction** (`web/src/api/gesture.ts`). The app holds only a guarded API: every method
  except a listed set of reads needs a gesture bound to the action - a trusted click, submit or Enter/Space, on an element
  whose `data-action` names that write, used for one write only, inside its handler (`withGesture`). Effects, timers and
  code after an await cannot write. The one named exception, `sendSceneOneMessage()`, takes no arguments and sends only
  the scene-1 customer message.
- **Replay is a reset.** `POST /sandbox/reset { replay: true }` makes a fresh cell; the old cell's streams hear `replay`,
  so every open tab re-reads the (empty) state and starts the story at scene 1. A plain Reset only clamps.

Tests: a property test over every combination of server facts (web/tests/story.test.ts), two-tab replay (unit and live
E2E), and an E2E that `?scene=free` then entering the story makes no request that approves or files.

## Limits and operation

- **One replica only.** Cells live in memory, and so do the Data Protection keys that sign the `vsbx` cookie. A second
  replica could neither find a visitor's cell nor read their cookie; scaling out needs shared keys and session affinity.
- A cell ends after 60 minutes without use (`Sandbox:IdleMinutes`); at most 300 per replica (`Sandbox:MaxCells`), the
  longest unused is evicted. Everything is gone on restart; the page then starts a fresh sandbox by itself.
- New cells: 30 a minute per client address (`Sandbox:Limits:CellsPerMinutePerIp`); a visitor whose cell is alive spends
  nothing by reloading. Writes 60 a minute per cell, complaints 20 per 10 minutes per cell, 3 live tabs per cell (a fourth
  takes over and the oldest is paused with "Use it here").
- `X-Forwarded-For` is not trusted by default. Behind Azure Container Apps, where the ingress is the only way in, set
  `Sandbox__TrustForwardedFor=true` in the app settings.
- Every `/sandbox` and `/vetoable` answer is `Cache-Control: no-store`; pages carry a CSP, `nosniff`,
  `Referrer-Policy: no-referrer` and `frame-ancestors 'none'`. Emails never leave the cell (no SMTP in the image).

## Honest notes

- **The demo assistant both talks to the customer and proposes changes.** That goes against ROADMAP §27 ("whoever talks to
  the outside world never changes data"): in a real deployment the chat bot only files the customer's request, and a
  separate agent, with no channel to the outside, proposes the change. The sandbox merges them until customer chat and
  requests exist as their own parts (planned together with the customer-chat component).
- The parts marked "✓ Vetoable" for the assistant's trace, the order history with Verify and "What the assistant can see"
  show Vetoable data from its logs and tools, but are served by this host (`/sandbox/agent/*`, `/sandbox/orders/*/history`,
  `/sandbox/verify`). Those endpoints move into the library before v0.1; today only `/vetoable/changesets` is the library's
  HTTP API, and the only ready-made UI component is the Blazor `<VetoableApprovals/>`.
- The assistant is scripted: it understands a few phrasings in English and says so for anything else. Its "Decided" lines
  are labelled "(scripted demo model)"; they are not a model's reasoning.
- Refunds are per item: one refund per order line, never more than it cost (the shop's own rule in `RefundService`); two
  identical proposals approved at the same moment cannot pay twice - the second fails at apply.
