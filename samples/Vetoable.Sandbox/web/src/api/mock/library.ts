// A fetch-level fake of the library's API (/vetoable, openapi/vetoable.json) over the mock's own store, so the library's
// windows (@vetoable/elements) work in mock mode on the same data as the sandbox: a refund the scripted assistant proposes
// waits in <vetoable-inbox>, approving it there applies it in the mock shop (through mock/decisions.ts, the mock's rules:
// the author can't approve, 412 on a stale version...), and the audit window verifies the same hash chain the sandbox's
// "break it" tampers with. Answers are the server's wire shapes, errors its problem details with their codes.
//
//   new VetoableClient({ baseUrl: '/vetoable', auth: { token }, fetch: libraryFetch(store, 'nora'),
//                        eventSource: libraryEventSource(store, 'nora') })
//
// Split: library/http.ts (request, answers, problems, pages), library/wire.ts (PersonChangeSet, audit), library/runs.ts
// (agent runs, what the agent sees), library/chat.ts (staff chat), library/events.ts (the event stream).
import type { components, EventSourceFactory } from '@vetoable/client';
import { ApiError } from '../client';
import type { MockStore } from './store';
import type { W } from './data';
import * as decisions from './decisions';
import { answer, csrf, etag, fail, nameOf, page, readIfMatch, required, RIGHTS, type Person, type Req } from './library/http';
import { auditView, changeWire, touches, verifyWire } from './library/wire';
import { AGENT_ID, agentSees, runs, runSummary, seesRuns } from './library/runs';
import { listConversations, listMessages, sendMessage, startConversation } from './library/chat';
import { askQuestion, listQuestions } from './library/questions';
import { eventSource, eventsResponse } from './library/events';

export type { Person as LibraryPerson } from './library/http';
export { STAFF_CHAT_REPLY } from './library/chat';

type S = components['schemas'];
const STATUSES = ['Pending', 'Approved', 'Applied', 'Rejected', 'Withdrawn', 'Expired', 'Stale', 'Failed', 'Reverted'];
const BASE = '/vetoable';

/** A fetch for new VetoableClient({ baseUrl: '/vetoable', auth: { token }, fetch, eventSource }) acting as `person`. */
export function libraryFetch(store: MockStore, person: Person): typeof fetch {
  return async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const request = typeof input === 'object' && 'url' in input && !(input instanceof URL) ? input : null;
    const url = new URL(request ? request.url : String(input), 'http://mock.invalid');
    const at = url.pathname.indexOf(BASE);
    const r: Req = {
      st: store,
      me: person,
      method: (init?.method ?? request?.method ?? 'GET').toUpperCase(),
      path: at < 0 ? url.pathname : url.pathname.slice(at + BASE.length) || '/',
      query: url.searchParams,
      headers: new Headers(init?.headers ?? request?.headers),
      body: null,
      signal: init?.signal ?? request?.signal ?? null,
    };
    try {
      if (typeof init?.body === 'string' && init.body !== '') {
        try {
          r.body = JSON.parse(init.body) as unknown;
        } catch {
          throw store.problem(400, 'The body is not JSON.');
        }
      }
      if (r.path === '/events' && r.method === 'GET') {
        const from = Number(r.headers.get('Last-Event-ID') ?? r.query.get('lastEventId') ?? 0);
        return eventsResponse(store, person, Number.isFinite(from) ? from : 0, r.signal);
      }
      await store.wait();
      return await route(r);
    } catch (e) {
      if (e instanceof ApiError) return fail(e);
      return fail(new ApiError({ status: 500, title: 'Internal Server Error', detail: String(e), code: undefined }));
    }
  };
}

/** An EventSourceFactory for the client's stream: 'ready', then a 'changeset' per transition as the store moves. */
export function libraryEventSource(store: MockStore, person: Person): EventSourceFactory {
  return eventSource(store, person);
}

// ---- routes ------------------------------------------------------------------------------------------------------------

async function route(r: Req): Promise<Response> {
  const seg = r.path.split('/').filter(Boolean).map(decodeURIComponent);
  const [a, b, c, d, e] = seg;
  const get = r.method === 'GET';
  const post = r.method === 'POST';
  if (get && a === 'meta' && seg.length === 1) return meta(r);
  if (a === 'changesets') {
    if (seg.length === 1 && get) return listChanges(r);
    if (seg.length === 1 && post) {
      csrf(r);
      throw r.st.problem(422, 'In this sandbox the assistant proposes changes, from the shop chat; a person cannot propose one here.', 'refused');
    }
    if (seg.length === 2 && get) return one(r, b!);
    if (seg.length === 3 && c === 'questions') {
      if (get) return listQuestions(r, b!);
      if (post) {
        csrf(r);
        return askQuestion(r, b!);
      }
    }
    if (seg.length === 3 && post) return decide(r, b!, c!);
  }
  if (get && a === 'records' && seg.length === 3 && (c === 'summary' || c === 'history')) return c === 'summary' ? recordSummary(r, b!) : recordHistory(r, b!);
  if (get && a === 'audit') {
    if (seg.length === 1) return listAudit(r);
    if (seg.length === 2 && b === 'verify') return verify(r);
    if (seg.length === 2 && b === 'export') return exportAudit(r);
  }
  if (get && a === 'agents' && b === 'runs') {
    if (seg.length === 2) return listRuns(r);
    if (seg.length === 3) return oneRun(r, c!);
  }
  if (a === 'agents' && b === 'chat' && c === 'conversations') {
    if (seg.length === 3 && get) return listConversations(r);
    if (seg.length === 3 && post) {
      csrf(r);
      return startConversation(r);
    }
    if (seg.length === 5 && e === 'messages' && get) return listMessages(r, d!);
    if (seg.length === 5 && e === 'messages' && post) {
      csrf(r);
      return sendMessage(r, d!, () => waitingFor(r).map((card) => String(card.id)));
    }
  }
  if (get && a === 'agents') {
    if (seg.length === 1) throw r.st.problem(403, "Only an administrator reads the agents' profiles.");
    if (seg.length === 3 && c === 'view') return agentView(r, b!);
  }
  // ADR 0030: the settings are for people who hold the settings right; nobody in the sandbox does.
  if (get && a === 'settings' && seg.length === 1) throw r.st.problem(403, 'Only someone who may view the settings sees them.');
  throw r.st.problem(404, `There is no ${r.method} ${BASE}${r.path} here.`);
}

function meta(r: Req): Response {
  const features = { changes: true, records: true, audit: true, agentRuns: true, agents: true, chat: true, events: true, ask: true, settings: true };
  return answer({ apiVersion: '1', me: { id: r.me, name: nameOf(r.me), kind: 'person', staff: true }, features, can: { ...RIGHTS[r.me], rights: { 'trial.create': false } }, seam: 1, seamLevel: 1, packages: [], extensions: [] } satisfies S['Meta']);
}

/** Newest first. */
const cards = (r: Req): W[] => [...r.st.cards.values()].reverse();
const waitingFor = (r: Req): W[] => cards(r).filter((card) => changeWire(r.st, card, r.me, false).canApprove);

function listChanges(r: Req): Response {
  const view = r.query.get('view') ?? 'all';
  if (!['all', 'waiting-for-me', 'mine'].includes(view)) throw r.st.problem(400, 'view is all, waiting-for-me or mine.');
  const statuses = (r.query.get('status') ?? '').split(',').filter(Boolean);
  if (statuses.some((s) => !STATUSES.includes(s))) throw r.st.problem(400, `status is one or more of ${STATUSES.join(', ')}.`);
  let list = view === 'waiting-for-me' ? waitingFor(r) : view === 'mine' ? cards(r).filter(() => r.me === 'priya') : cards(r);
  if (statuses.length && view !== 'waiting-for-me') list = list.filter((card) => statuses.includes(String(card.libraryStatus)));
  const p = page(r, list);
  return answer({ items: p.items.map((card) => changeWire(r.st, card, r.me, false)), next: p.next } satisfies S['ChangeSetPage']);
}

function own(r: Req, card: W): Response {
  const wire = changeWire(r.st, card, r.me, true);
  return answer(wire, 200, { ETag: etag(wire.version) });
}

function one(r: Req, id: string): Response {
  return own(r, r.st.card(id));
}

async function decide(r: Req, id: string, name: string): Promise<Response> {
  csrf(r);
  const card = r.st.card(id);
  const version = readIfMatch(r);
  const reason = ((r.body ?? {}) as { reason?: unknown }).reason;
  try {
    if (name === 'approve') await decisions.approve(r.st, id, r.me, version);
    else if (name === 'reject') await decisions.reject(r.st, id, r.me, typeof reason === 'string' ? reason : '', version);
    else if (name === 'withdraw') await decisions.withdraw(r.st, id, r.me, version);
    else if (name === 'revert') await decisions.takeBack(r.st, id, r.me, version);
    else if (name === 'apply') {
      r.st.ifMatch(card, version);
      throw r.st.problem(409, 'A change applies itself when its last approval is given; there is nothing to apply.');
    } else throw r.st.problem(404, `There is no POST ${BASE}${r.path} here.`);
  } catch (e) {
    // 412: nothing was done; the answer carries the change as it is now (U9).
    if (e instanceof ApiError && e.status === 412) return fail(e, changeWire(r.st, card, r.me, true));
    throw e;
  }
  return own(r, card);
}

// ---- records -----------------------------------------------------------------------------------------------------------

/** The record must exist in the shop (an order or an order line); the changes that touch it, newest first. */
function onRecord(r: Req, entity: string): { key: string; list: W[] } {
  const key = required(r, 'key');
  const exists =
    entity === 'Order'
      ? r.st.orders.some((o) => String(o.id) === key)
      : entity === 'OrderLine'
        ? r.st.orders.some((o) => o.lines.some((l) => String(l.id) === key))
        : false;
  if (!exists) throw r.st.problem(404, `There is no ${entity} ${key} you may read.`);
  return { key, list: cards(r).filter((card) => touches(card, entity, key)) };
}

function recordSummary(r: Req, entity: string): Response {
  const { key, list } = onRecord(r, entity);
  const newest = list[0];
  return answer({
    entity,
    key,
    waiting: list.filter((c) => c.libraryStatus === 'Pending').length,
    approved: list.filter((c) => c.libraryStatus === 'Approved').length,
    capped: false,
    lastChangeId: newest ? String(newest.id) : null,
    lastChangedAtUtc: newest ? String(newest.proposedAt) : null,
  } satisfies S['RecordSummary']);
}

function recordHistory(r: Req, entity: string): Response {
  const { list } = onRecord(r, entity);
  const p = page(r, list);
  return answer({
    items: p.items.map((card) => ({
      change: changeWire(r.st, card, r.me, false),
      audit: r.st.audit.filter((a) => a.changeSetId === card.id).map(auditView),
    })),
    next: p.next,
  } satisfies S['RecordHistoryPage']);
}

// ---- audit -------------------------------------------------------------------------------------------------------------

/** Auditors read all of it with any filter; anyone else only the entries of one change they may see. */
function listAudit(r: Req): Response {
  const changeSet = r.query.get('changeSet');
  const record = r.query.get('record');
  const actor = r.query.get('actor');
  const from = r.query.get('from');
  const to = r.query.get('to');
  if (!RIGHTS[r.me].readAudit && (!changeSet || record || actor)) throw r.st.problem(403, 'Only an auditor reads the whole audit log.');
  if (changeSet) r.st.card(changeSet);
  let entries = r.st.audit.map(auditView);
  if (changeSet) entries = entries.filter((x) => x.changeSetId === changeSet);
  if (record) {
    const i = record.indexOf(':');
    if (i < 1) throw r.st.problem(400, 'record is Entity:key.');
    const ids = new Set(cards(r).filter((card) => touches(card, record.slice(0, i), record.slice(i + 1))).map((card) => String(card.id)));
    entries = entries.filter((x) => ids.has(x.changeSetId));
  }
  if (actor) entries = entries.filter((x) => x.actor === actor || x.actor.startsWith(`${actor} via `));
  entries = inRange(r, entries, from, to);
  return answer(page(r, entries, 100, 500) satisfies S['AuditPage']);
}

function inRange<T extends { atUtc: string }>(r: Req, entries: T[], from: string | null, to: string | null): T[] {
  const time = (s: string) => {
    const t = Date.parse(/[zZ]|[+-]\d\d:?\d\d$/.test(s) ? s : `${s}Z`);
    if (Number.isNaN(t)) throw r.st.problem(400, 'from and to are ISO 8601 times.');
    return t;
  };
  const lo = from ? time(from) : -Infinity;
  const hi = to ? time(to) : Infinity;
  return entries.filter((x) => Date.parse(x.atUtc) >= lo && Date.parse(x.atUtc) < hi);
}

function verify(r: Req): Response {
  const changeSet = r.query.get('changeSet');
  if (changeSet) r.st.card(changeSet);
  else if (!RIGHTS[r.me].readAudit) throw r.st.problem(403, 'Only an auditor verifies the whole log; anyone may verify one change they see.');
  return answer(verifyWire(r.st, changeSet || null));
}

/** JSON lines: every entry in range, oldest first, then {verify, upToSeq} of the whole log up to the same head. */
function exportAudit(r: Req): Response {
  if (!RIGHTS[r.me].readAudit) throw r.st.problem(403, 'Only an auditor exports the audit log.');
  const entries = inRange(r, r.st.audit.map(auditView), r.query.get('from'), r.query.get('to'));
  const head = r.st.audit.length ? r.st.audit[r.st.audit.length - 1]!.seq : 0;
  const lines = [...entries.map((x) => JSON.stringify(x)), JSON.stringify({ verify: verifyWire(r.st, null), upToSeq: head })];
  return new Response(lines.join('\n') + '\n', { status: 200, headers: { 'Content-Type': 'application/x-ndjson' } });
}

// ---- the agent ---------------------------------------------------------------------------------------------------------

const visibleRuns = (r: Req) => (seesRuns(r.me, RIGHTS[r.me].viewAgentRuns) ? runs(r.st) : []);

function listRuns(r: Req): Response {
  const agent = r.query.get('agent');
  const changeSet = r.query.get('changeSet');
  let list = visibleRuns(r);
  if (r.query.get('mine') === 'true') list = list.filter(() => r.me === 'priya');
  if (agent) list = list.filter(() => agent === AGENT_ID || agent === AGENT_ID.split(":")[1]);
  if (changeSet) list = list.filter((run) => run.proposed.includes(changeSet));
  const p = page(r, list);
  return answer({ items: p.items.map(runSummary), next: p.next } satisfies S['AgentRunPage']);
}

function oneRun(r: Req, id: string): Response {
  const run = visibleRuns(r).find((x) => x.id === id);
  if (!run) throw r.st.problem(404, 'There is no such run you may see.');
  const p = page(r, run.steps, 50, 50);
  return answer({ run: runSummary(run), steps: p.items, next: p.next } satisfies S['AgentRun']);
}

function agentView(r: Req, id: string): Response {
  if (id !== AGENT_ID && id !== AGENT_ID.split(":")[1]) throw r.st.problem(404, `There is no agent ${id} with a profile.`);
  const forWhom = r.query.get('for');
  if (forWhom && forWhom !== 'me' && forWhom !== r.me) throw r.st.problem(403, 'Only an administrator sees what the agent sees for someone else.');
  return answer(agentSees(r.me));
}
