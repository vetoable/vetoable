// The library's API in mock mode (api/mock/library.ts): the real VetoableClient against the fetch-level mock, on the same
// store as the sandbox's mock, and every answer held to openapi/vetoable.json.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError, VetoableClient, memorySink } from '@vetoable/client';
import spec from '../../../../openapi/vetoable.json';
import { check } from '../../../../web/packages/client/test/schema';
import { MockSandboxApi } from '../src/api/mock';
import { libraryEventSource, libraryFetch, STAFF_CHAT_REPLY, type LibraryPerson } from '../src/api/mock/library';
import type { MockStore } from '../src/api/mock/store';

const clients: VetoableClient[] = [];
afterEach(() => {
  for (const c of clients.splice(0)) c.close();
});

function clientFor(store: MockStore, person: LibraryPerson, stream = true): VetoableClient {
  const c = new VetoableClient({
    baseUrl: '/vetoable',
    auth: { token: async () => 'x' },
    fetch: libraryFetch(store, person),
    ...(stream ? { eventSource: libraryEventSource(store, person) } : {}),
  });
  clients.push(c);
  return c;
}

/** The vase complaint through the shop chat, and the assistant's run to its proposal. */
async function vase() {
  const api = new MockSandboxApi({ latency: 0, speed: 0 });
  const store = api.store;
  await api.chat(10249, 'The vase arrived broken.');
  await vi.waitFor(() => expect([...store.cards.values()].length).toBe(1));
  await vi.waitFor(() => expect(store.feed.some((f) => f.kind === 'proposed')).toBe(true));
  const id = String([...store.cards.keys()][0]);
  return { api, store, id };
}

async function failure(p: Promise<unknown>): Promise<ApiError> {
  const e = await p.then(
    () => null,
    (x: unknown) => x,
  );
  expect(e).toBeInstanceOf(ApiError);
  return e as ApiError;
}

/** The raw answer of the mock, checked against the spec's schema for that answer. */
async function wire(store: MockStore, person: LibraryPerson, path: string, schema: string, init: RequestInit = {}) {
  const res = await libraryFetch(store, person)(`/vetoable${path}`, { headers: { Authorization: 'Bearer x' }, ...init });
  const body: unknown = await res.json();
  expect(check(spec, { $ref: `#/components/schemas/${schema}` }, body), `${path} as ${schema}`).toEqual([]);
  return { res, body };
}

describe('the library API over the mock store', () => {
  it('meta: staff, all features, rights per person', async () => {
    const { store } = await vase();
    const nora = await clientFor(store, 'nora').meta();
    expect(nora?.me).toEqual({ id: 'nora', name: 'Nora Lind', kind: 'person', staff: true });
    expect(nora?.can).toEqual({ readAudit: true, viewAgentRuns: false, administer: false, viewReviewRecord: false, viewSettings: false, rights: { 'trial.create': false } });
    expect(Object.values(nora?.features ?? {}).every(Boolean)).toBe(true);
    expect((await clientFor(store, 'priya').meta())?.can).toEqual({ readAudit: false, viewAgentRuns: true, administer: false, viewReviewRecord: false, viewSettings: false, rights: { 'trial.create': false } });
    await wire(store, 'marcus', '/meta', 'Meta');
  });

  it('the proposal waits for Nora with a title; it is Priya’s own; answers match the spec', async () => {
    const { store, id } = await vase();
    const nora = clientFor(store, 'nora');
    const waiting = await nora.listChangeSets({ view: 'waiting-for-me' });
    expect(waiting.items.map((c) => [c.id, c.title, c.status, c.can.approve])).toEqual([[id, 'Refund $49.90 · Order 10249', 'waiting', true]]);
    expect(waiting.items[0]!.author).toMatchObject({ person: 'Priya Raman', via: 'Northwind Assistant' }); // by name (authorName)
    expect(waiting.items[0]!.whyYou?.text).toBe('Refunds up to $500 need one approval.');

    const priya = clientFor(store, 'priya');
    const mine = await priya.listChangeSets({ view: 'mine' });
    expect(mine.items.map((c) => [c.id, c.can.approve, c.can.withdraw])).toEqual([[id, false, true]]);
    expect((await priya.listChangeSets({ view: 'waiting-for-me' })).items).toEqual([]);
    expect((await nora.listChangeSets({ view: 'mine' })).items).toEqual([]);
    expect((await nora.listChangeSets({ view: 'all', status: ['Applied'] })).items).toEqual([]);

    // Its own answer reads the rows and, for Priya, links the run that proposed it.
    const forSam = await priya.getChangeSet(id);
    expect(forSam).toMatchObject({ version: 1, outOfDate: false, runId: expect.stringContaining('chat:priya:') });
    expect(forSam.agentWork).toMatchObject({ startedBy: 'chat', refused: false, entitiesRead: ['Order', 'Customer'] });
    expect(forSam.agentWork?.tools).toEqual(['describe_entity', 'get', 'refunds_issue']);
    expect((await nora.getChangeSet(id)).runId).toBeNull();
    expect(forSam.records.find((r) => r.entity === 'OrderLine')?.fields[0]).toMatchObject({ field: 'Refunded', before: '0', after: '49.9', type: 'money', currency: 'USD' });

    await wire(store, 'nora', '/changesets?view=waiting-for-me', 'ChangeSetPage');
    const { res } = await wire(store, 'priya', `/changesets/${id}`, 'PersonChangeSet');
    expect(res.headers.get('ETag')).toBe('"v1"');
  });

  it('approving in the window applies it in the shop; an old version is 412 with the change as it is now', async () => {
    const { store, id } = await vase();
    const before = store.findOrder(10249).refunded;
    const nora = clientFor(store, 'nora');
    expect((await failure(clientFor(store, 'priya').approve(id, 1))).status).toBe(403);
    const after = await nora.approve(id, 1);
    expect(after).toMatchObject({ status: 'applied', version: 2, approvals: 1 });
    expect(after.decisions).toEqual([expect.objectContaining({ by: 'Nora Lind', decision: 'approve' })]);
    expect(store.findOrder(10249).refunded).toBeCloseTo(before + 49.9);

    const stale = await failure(clientFor(store, 'marcus').approve(id, 1));
    expect([stale.status, stale.code, stale.movedOn]).toEqual([412, 'version-mismatch', true]);
    expect(stale.problem.current).toMatchObject({ id, version: 2, status: 'Applied' });
    expect((await failure(clientFor(store, 'marcus').approve(id, 2))).code).toBe('conflict');
    expect((await failure(nora.revert(id, 2))).code).toBe('refused');
    expect((await failure(nora.apply(id, 2))).code).toBe('conflict');
  });

  it('reject and withdraw go through the mock’s rules', async () => {
    const { store, id } = await vase();
    expect((await failure(clientFor(store, 'nora').withdraw(id, 1))).status).toBe(403);
    const rejected = await clientFor(store, 'marcus').reject(id, 1, 'Photo needed');
    expect(rejected).toMatchObject({ status: 'rejected', reason: 'Photo needed', version: 2 });
    expect((await failure(clientFor(store, 'priya').withdraw(id, 2))).code).toBe('conflict');
  });

  it('a write without a Bearer token needs X-Vetoable-Request', async () => {
    const { store, id } = await vase();
    const res = await libraryFetch(store, 'nora')(`/vetoable/changesets/${id}/approve`, { method: 'POST', headers: { 'If-Match': '"v1"' } });
    expect(res.status).toBe(403);
    expect(await res.json()).toMatchObject({ code: 'csrf-header-missing' });
    expect((await libraryFetch(store, 'nora')('/vetoable/nowhere')).status).toBe(404);
  });

  it('Priya sees the assistant’s run with its tool calls; Nora does not', async () => {
    const { store, id } = await vase();
    const priya = clientFor(store, 'priya');
    const list = await priya.listAgentRuns();
    expect(list.items).toHaveLength(1);
    expect(list.items[0]).toMatchObject({ agent: 'agent:assistant', actingFor: 'priya', kind: 'chat', proposed: [id] });
    const run = await priya.getAgentRun(list.items[0]!.id);
    expect(run.steps[0]).toMatchObject({ kind: 'message', role: 'user', text: 'The vase arrived broken.' });
    const customer = run.steps.find((s) => s.kind === 'result' && s.result?.includes('"Email":"***"'));
    expect(customer?.name).toBe('get');
    expect(run.steps.find((s) => s.kind === 'call' && s.name === 'refunds_issue')?.arguments).toContain('"orderId":10249');
    expect(run.steps.find((s) => s.kind === 'proposed')?.changeSetId).toBe(id);
    expect((await priya.listAgentRuns({ changeSet: 'nope' })).items).toEqual([]);

    const nora = clientFor(store, 'nora');
    expect((await nora.listAgentRuns()).items).toEqual([]);
    expect((await failure(nora.getAgentRun(list.items[0]!.id))).status).toBe(404);
    await wire(store, 'priya', '/agents/runs', 'AgentRunPage');
    await wire(store, 'priya', `/agents/runs/${encodeURIComponent(list.items[0]!.id)}`, 'AgentRun');
  });

  it('audit: intact, then broken after the sandbox’s tamper; auditors only for the whole log', async () => {
    const { api, store, id } = await vase();
    const nora = clientFor(store, 'nora');
    await nora.approve(id, 1);
    expect(await nora.verifyAudit()).toMatchObject({ intact: true, firstBroken: null, checked: 3 });
    const entries = await nora.listAudit();
    expect(entries.items.map((e) => [e.event, e.actor])).toEqual([
      ['Proposed', 'priya via agent:assistant'],
      ['Approved', 'nora'],
      ['Applied', 'nora'],
    ]);
    expect((await nora.listAudit({ actor: 'priya' })).items).toHaveLength(1);

    const t = await api.tamper();
    const broken = await nora.verifyAudit();
    expect(broken).toMatchObject({ intact: false, firstBroken: t.seq });
    expect(broken.problems).toEqual([expect.objectContaining({ code: 'entry-changed', changeSetId: id, seq: t.seq })]);
    const one = await clientFor(store, 'priya').verifyAudit(id);
    expect(one.entries.map((e) => e.state)).toEqual(['ok', 'broken', 'unchecked']);

    const priya = clientFor(store, 'priya');
    expect((await failure(priya.verifyAudit())).code).toBe('forbidden');
    expect((await failure(priya.listAudit())).code).toBe('forbidden');
    expect((await priya.listAudit({ changeSet: id })).items).toHaveLength(3);

    const sink = memorySink();
    const exported = await nora.exportAudit({}, sink);
    expect(exported).toMatchObject({ complete: true, entries: 3, upToSeq: 3 });
    expect(exported.verify?.intact).toBe(false);
    await wire(store, 'nora', '/audit', 'AuditPage');
    await wire(store, 'nora', '/audit/verify', 'AuditVerifyResult');
  });

  it('record badge and history of Order 10249 show the change with its audit', async () => {
    const { store, id } = await vase();
    const nora = clientFor(store, 'nora');
    expect(await nora.recordSummary('Order', '10249')).toMatchObject({ waiting: 1, lastChangeId: id });
    await nora.approve(id, 1);
    expect(await nora.recordSummary('Order', '10249')).toMatchObject({ waiting: 0, lastChangeId: id });
    const history = await nora.recordHistory('Order', '10249');
    expect(history.items.map((h) => [h.change.id, h.change.status])).toEqual([[id, 'applied']]);
    expect(history.items[0]!.audit.map((a) => a.event)).toEqual(['Proposed', 'Approved', 'Applied']);
    expect((await nora.recordHistory('Order', '10250')).items).toEqual([]);
    expect((await failure(nora.recordSummary('Order', '99999'))).status).toBe(404);
    await wire(store, 'nora', '/records/Order/history?key=10249', 'RecordHistoryPage');
    await wire(store, 'nora', '/records/Order/summary?key=10249', 'RecordSummary');
  });

  it('what the agent sees: its profile for me; the profiles list is for administrators', async () => {
    const { store } = await vase();
    const priya = clientFor(store, 'priya');
    const view = await priya.getAgentView('agent:assistant');
    expect(view).toMatchObject({ agent: 'agent:assistant', actingFor: 'priya', profile: 'declared' });
    expect(view.entities.find((e) => e.name === 'Customer')?.fields.find((f) => f.name === 'Email')?.sensitive).toBe(true);
    expect(view.notVisible.map((n) => n.kind)).toEqual(['entity', 'action', 'field', 'field']);
    expect(view.raw.describeEntity.Order).toContain('"entity":"Order"');
    expect((await failure(priya.listAgents())).status).toBe(403);
    expect((await failure(priya.getSettings())).status).toBe(403); // ADR 0030: nobody in the sandbox holds the settings right
    expect((await clientFor(store, 'nora').meta())?.features.settings).toBe(true);
    expect((await failure(priya.getAgentView('agent:assistant', 'nora'))).status).toBe(403);
    await wire(store, 'priya', '/agents/agent%3Aassistant/view', 'AgentSees');
  });

  it('staff chat: a scripted honest reply with the changes waiting for me; a retry runs nothing', async () => {
    const { store, id } = await vase();
    const nora = clientFor(store, 'nora');
    const turn = await nora.sendChatMessage(null, 'What is waiting for me?', 'm1');
    expect(turn.conversation?.audience).toBe('staff');
    expect(turn.messages.map((m) => m.role)).toEqual(['me', 'assistant']);
    expect(turn.messages[1]!.parts[0]!.text).toBe(STAFF_CHAT_REPLY);
    expect(turn.messages[1]!.parts.find((p) => p.kind === 'change-ref')?.changeSetId).toBe(id);
    const again = await nora.sendChatMessage(turn.conversationId, 'What is waiting for me?', 'm1');
    expect(again.messages.map((m) => m.id)).toEqual(turn.messages.map((m) => m.id));
    expect((await nora.listChatMessages(turn.conversationId)).items).toHaveLength(2);
    expect((await failure(clientFor(store, 'marcus').listChatMessages(turn.conversationId))).status).toBe(404);
    await wire(store, 'nora', `/agents/chat/conversations/${turn.conversationId}/messages`, 'ChatMessagePage');
  });

  it('the stream: ready, then lists re-read when the assistant proposes again (event source and fetch reader)', async () => {
    const { api, store } = await vase();
    for (const stream of [true, false]) {
      const nora = clientFor(store, 'nora', stream);
      const changed = vi.fn();
      const off = nora.onListsChanged(changed);
      await vi.waitFor(() => expect(nora.connection).toBe('open'));
      const n = store.cards.size;
      await api.chat(10249, stream ? 'The napkins never arrived.' : 'The glasses arrived broken.');
      await vi.waitFor(() => expect(store.cards.size).toBe(n + 1));
      await vi.waitFor(() => expect(changed).toHaveBeenCalled(), { timeout: 2000 });
      expect((await nora.listChangeSets({ view: 'waiting-for-me' })).items).toHaveLength(n + 1);
      off();
    }
  });
});
