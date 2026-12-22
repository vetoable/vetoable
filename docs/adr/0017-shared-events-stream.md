# ADR 0017: One live stream of everything a person may see (`GET /vetoable/events`)

Status: accepted (2026-12-09). Sprint 6, epic E3 (design: embeddable windows, §7, U3, U4, U5; failure matrix §11). Extends ADR 0008
and ADR 0015.

## Context
The windows share one client per page and need to hear about every change the person may see, not one change at a time
(`/changesets/{id}/events`). The sandbox's fourth tab hung because each tab held its own streams (review 1.1). A transition
commits its audit entry in the same write (R7), and the database assigns the audit `Seq`; transactions commit in another order
than they took their numbers, so a reader may see 105 before 104.

## Decision
1. **Position = audit `Seq`.** No new table. The SSE `id` of a message is the `Seq` of its audit entry, so `Last-Event-ID` is a
   cursor the database keeps across restarts. The store reads `GetAuditAfterAsync(afterSeq, limit)`: entries in `Seq` order with
   the version their transition made (the ChangeSet's n-th audit entry made version n: one entry per transition, R7), and
   `GetAuditHeadAsync()`, the last committed `Seq`. Both are required members of `IChangeSetStore`, with no default over
   `GetAuditAsync`: a default would read the whole log on every poll (review E3-2).
2. **One reader per store; holes are waited for, 2 s.** While any stream is open, one reader per store (§8) reads the log once per interval, whatever the number of streams, and fans the entries out to all of them
   (review E3-1). It passes consecutive numbers only. When the next number is missing but a later one is committed, it waits up
   to 2 s from the moment it first saw the hole (a transaction in flight), then takes it for a rollback and goes on. When it
   starts, it starts at the head, but a hole in the last entries whose next entry was written less than 2 s ago is treated the
   same way: it starts below it. A stream started without a cursor starts where the reader is and does not repeat the entries
   that were already above a hole. The reader keeps the last 4096 entries it passed, each with only its Seq, change id, event, version, time and the
   author's subject (a few hundred bytes: about 1-2 MB per mapping at most), and the changes of its last pass whole (at most one
   batch, 200); diffs are never kept for the window; a stream resumed from further back reads
   its own backlog up to them (the reader has waited for those holes already), then joins.
3. **Rights when each event is sent.** The reader reads each batch's changes once for all streams. The author's subject sees
   its change without a read; for anyone else, for each entry the stream asks
   `PeopleView.MaySeeAsync` (on the last pass's copy of the change, or one read again for an older entry) for the stream's person, with the host's rights as they are now: a right taken away mid-stream stops
   the next event. An entry the person may not see is never sent; the cursor moves past it with an id-only block (no event).
4. **Events carry only `{type, changeSetId, version}`** (U3). The window re-reads the change with its own rights; flags,
   values and reasons never travel in the stream.
   Later, not in this ADR: `records` (entity and key of the touched rows) arrives with E2's record index, and only for people
   who may read that entity (otherwise empty: secret keys, X14); `run.updated {runId}` arrives with agent runs (E5) as a
   process signal without a cursor.
5. **Resume and resync.** `Last-Event-ID` resumes after that `Seq`; `?lastEventId=` carries the same cursor for a client that
   cannot set the header (a new EventSource after the old one gave up), and the header wins when both are sent. More than 10 000 entries behind the head, a cursor ahead of
   the head (another database) or one that is not a number: `resync` (`too-far-behind` / `unknown-cursor`) with the head as its
   id; the client re-reads every open resource and the stream goes on from there.
6. **At most 8 streams per person, the oldest is evicted** (U4). A new stream never gets refused; the oldest of that person
   gets `evicted` and ends. The client stops (EventSource: `close()`) and polls every 30 s.
7. **Keep-alive.** `: ping` every 15 s; the stream ends after 30 minutes and the client reconnects with `Last-Event-ID`.
   Agents and machines get 401, like the rest of the API for people. `MapVetoableEvents()` maps it, tagged
   `VetoableFeature.Events` (so `/meta` reports it). With the host's `vetoable:staff` policy (ADR 0016 §9), a signed-in user who
   does not meet it gets 403 `forbidden` before the stream starts and never takes one of the eight places.
8. **One reader per store, not per process** (tenants). A host may resolve a different `IChangeSetStore` per request: a
   SaaS per tenant, the sandbox per visitor's cell. The readers of one mapping are keyed by the request's store: by default the
   store instance itself (a store that lives per tenant, as in the sandbox, is one key), or the host's
   `VetoableEventStreamOptions.Partition(http)` (for example the tenant id) when its store is created per request. A reader is
   created on the first stream of its key, shared by every stream of that key, reads through the store of a stream that is open
   (its request is alive), and never sees another key's log: two tenants' Seq numbers, cursors and changes stay apart. The 8
   streams per person count per key. When the last stream of a key closes, its reader stops polling and drops its window at
   once; the key itself is removed after `FeedIdle` (30 s) without a stream, so a reload reuses it.
   Memory: per key with an open stream, at most `Retain` window entries (4096, about 1-2 MB) and one batch of changes (200);
   a key without streams holds no window. A host with many tenants online lowers `Retain` (512: about 200 KB per tenant); a
   stream resumed from before the window reads its backlog itself (§2), so a small window costs reads, not events.
   Without `Partition`, a store created per request is a key per stream: still correct and isolated, only not shared.
   **Fail closed on a wrong `Partition`.** A key that two different stores share would mix their logs (cursors of one, ids
   and changes of the other). Each store names its source (`IChangeSetStore.SourceId`: Entity Framework - the provider, the
   database and Vetoable's schema; any other store - the instance itself, by default). A reader serves one source for its whole
   life: a stream whose store names another source under the same key is refused before it starts, 500 `misconfigured`
   ("Partition returned one key for two different stores"), and the error is logged. Nothing of the other source reaches it.
   The log names the source by a short SHA-256 of `SourceId` only (some providers' data source is free text, such as an Oracle
   descriptor); the comparison uses the whole value. When the refused store has no `SourceId` of its own (the default, per
   instance), the error says so: "This store's SourceId is per instance. A store made per request must implement IChangeSetStore.SourceId (the same value for the same audit log) to share a Partition key."

## Written limits
- A transaction that commits more than 2 s after a later number was seen is not announced on that stream (it is taken for a
  rollback). The windows also re-read on focus after 60 s (design §11); a fresh list read has it.
- The stream's version is the entry's place among its ChangeSet's entries, counted per row (an indexed `COUNT`). Storing the
  version in the audit row is left for the next change to Vetoable's tables.
- Eviction counts the streams of one process, and each process has its own reader. Several instances behind a balancer each allow 8.
- On SQL Server without `READ_COMMITTED_SNAPSHOT`, a read of the log waits for an uncommitted insert instead of seeing a hole;
  the order and the guarantee are the same, the stream is only later.
- SQLite writes one transaction at a time: holes do not occur there.
- The ids reveal how many audit entries were written between two of a person's events (not what they were).
