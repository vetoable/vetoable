# ADR 0015: The HTTP API is a written contract (spec first, CSRF, If-Match, pages)

Status: accepted (2026-12-09). Sprint 6, epic E1 (design: embeddable windows, §6, §8, U6, U9). Extends ADR 0010. Upgrading Vetoable's own tables between versions: [ADR 0025](0025-vetoable-upgrades-its-own-tables.md).

## Context
The embeddable windows (sprint 6) and their TypeScript client talk to `/vetoable/*` only. A mock that drifted from the server
cost the sandbox a review round (review 08.12, 3.5). The windows run in the host's pages with the host's cookie, and two tabs
may decide on the same change.

## Decision
1. **Spec first.** `openapi/vetoable.json` (OpenAPI 3.1) is the contract. It is written before the code that serves it.
   `OpenApiContractTests` generates a document from a host that maps the library's endpoints (Microsoft.AspNetCore.OpenApi, in
   the test only) and fails when paths, methods, path/query parameters, request bodies, status codes or schemas (property
   names and JSON types) differ. A second test sends real requests and checks every response body against the schemas of the
   file (no undeclared property, every required property present, nulls only where allowed). The client's types are generated
   from the file (E4).
2. **The JSON is Vetoable's, not the host's.** Responses are written with `VetoableHttpJson.Options` (web names, enums as
   names, strict numbers), so a host's `ConfigureHttpJsonOptions` cannot change the contract.
3. **Errors are ProblemDetails with `code`.** Every 4xx/5xx the endpoints answer has `application/problem+json` with `status`,
   `title`, `detail`, a stable `code` (`unauthenticated`, `not-found`, `bad-request`, `forbidden`, `conflict`, `refused`,
   `unavailable`, and the ones below) and `traceId`. Windows translate by `code`; `detail` is for people.
4. **CSRF** (E1 PR2). Every write (`POST`) that does not carry `Authorization: Bearer` must carry `X-Vetoable-Request: 1`;
   without it: 403, code `csrf-header-missing`, nothing runs. A cross-site form cannot set the header and a cross-origin
   `fetch` cannot send it without a preflight the host does not allow. Only Bearer is exempt: cookies, Windows auth
   (`Negotiate`) and demo headers are all sent by the browser on its own or by code we do not know, so they need the header.
5. **If-Match** (E1 PR2). `GET /changesets/{id}` and every decision answer carry `ETag: "v{version}"`. A decision (approve,
   reject, withdraw, apply, revert) may send `If-Match: "v{version}"` (the version the person saw) or `*`. A different
   version: 412, code `version-mismatch`, with `current`, the change as this person sees it now; nothing is written. The check
   is inside the write (the service compares the loaded version and writes with CAS on it), so no change can slip in between.
   A revert writes a new change, so it marks the original in the same write: `RevertProposed`, version + 1, still Applied,
   by CAS on the version it checked (`IChangeSetStore.TryInsertWithAsync`). Two people taking one change back from the same
   screen make one revert; the second gets 412 (409 without If-Match if the two writes really meet).
   Without `If-Match` a decision is unconditional, as before (RFC 9110); the windows always send it. A malformed `If-Match`
   (weak tag, a list, not `"v<n>"`) is 400.
6. **Pages** (E1 PR3). `GET /changesets?view=all|waiting-for-me|mine&status=&cursor=&limit=` answers `{items, next}`,
   newest first. `limit` is 1..100 (default 50). The store reads by keyset (`CreatedAt` descending, `Id` ascending), with the
   author's subject as a column for `mine`; rights are checked per item on at most 5 store pages per request, so a request
   never reads an unbounded list. A page may hold fewer than `limit` items with a `next` (rights filtered them); `next: null`
   means the end. `waiting-for-me` = Pending and `canApprove`. The cursor is opaque. The filter by record needs the record
   index and arrives with it (E2).
   Cost: one request reads at most 5 store pages and checks rights on at most 5 x `limit` changes (500 at `limit=100`), each
   check being the host's `CanApproveAsync` and `CanReadAsync` per entity, plus row scope. A host whose authorizer is slow
   should ask for smaller pages; the windows ask for 50.

## Written limits
- Pages never repeat a change, and a read from the first page holds every change committed before it started. `CreatedAt`
  comes from the proposing instance's clock before the insert commits, so a change committed late with a time behind a
  reader's cursor (another instance's clock behind, a slow commit) is not on that reader's later pages; it is on a fresh read
  from the first page. The windows read the first page again on every event (design §7). Taking the time inside the insert
  is left for later: it is in the change's audit hash and its expiry (`PagingOnEveryProvider.Keeps_the_late_commit_guarantee`).
- The contract test compares JSON types, not formats, enums or descriptions; those are kept by review and by the response test.
- The events stream (`/changesets/{id}/events`) is documented as `text/event-stream`; its event payloads are CloudEvents
  (ADR 0008) and are not described by the schema.
- `ChangeSets` gets the columns `AuthorId` and `AuthorKind` (E1 PR3). Vetoable creates its tables only when they are missing:
  a database created by an earlier preview must be recreated (no release has shipped). So that this is a plain message and not
  "no such column" on the first list, the tables carry a schema stamp (`vetoable.Schema`, `VetoableSchemaRow.Current`, raised
  with every change to them): at startup (`VetoableSchemaCheck`) and at first use, tables without it or with another version
  stop Vetoable with "Vetoable's tables in this database are from an older preview ... drop the tables ... and start again".
  Upgrades between versions come with the first release: [ADR 0025](0025-vetoable-upgrades-its-own-tables.md).
