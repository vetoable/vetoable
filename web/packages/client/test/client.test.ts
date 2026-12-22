import { afterEach, describe, expect, it, vi } from 'vitest';
import { ChangeCache } from '../src/cache.js';
import { VetoableClient, configure, getClient } from '../src/client.js';
import { versionOfETag, fillPath } from '../src/endpoints.js';
import { ApiError } from '../src/http.js';
import { normalizeAuthor, normalizeChange, normalizeServerText, normalizeStatus, parseStreamEvent } from '../src/normalize.js';
import type { EventSourceLike } from '../src/stream.js';
import { ID, ID2, fakeFetch, fakeServer, json, problem, wireChange } from './fixtures.js';

afterEach(() => {
  vi.useRealTimers();
});

describe('normalize', () => {
  it('maps server statuses to people words, and keeps unknown words as they came', () => {
    expect(normalizeStatus('Pending')).toBe('waiting');
    expect(normalizeStatus('Reverted')).toBe('taken-back');
    expect(normalizeStatus('Applied')).toBe('applied');
    expect(normalizeStatus('Archived')).toBe('archived');
  });

  it('reads the author and the assistant that asked for them', () => {
    expect(normalizeAuthor('sam via agent:assistant')).toEqual({ raw: 'sam via agent:assistant', person: 'sam', via: 'assistant', viaId: 'agent:assistant' });
    expect(normalizeAuthor('priya')).toEqual({ raw: 'priya', person: 'priya', via: null, viaId: null });
  });

  it('turns a PersonChangeSet into a change with flags exactly as sent', () => {
    const c = normalizeChange(wireChange({ canApprove: false, canRevert: true }));
    expect(c.can).toEqual({ approve: false, withdraw: false, apply: false, revert: true });
    expect(c.records[0]).toMatchObject({ entity: 'Order', key: '10249', kind: 'modified' });
    expect(c.records[1]!.kind).toBe('added');
    expect(c.outOfDate).toBe(false);
    expect(c.title).toBe('Refund $49.90 · Order 10249');
  });

  it('a waiting change whose fields carry "now" values is out of date; a decided one is not', () => {
    const fields = [{ field: 'Refunded', before: '0.00', after: '49.90', ref: null, now: '20.00' }];
    const ch = [{ entity: 'Order', key: '10249', kind: 'Modified' as const, fields }];
    expect(normalizeChange(wireChange({ changes: ch, outOfDate: null })).outOfDate).toBe(true); // the server did not say
    expect(normalizeChange(wireChange({ changes: ch })).records[0]!.fields[0]!.now).toBe('20.00');
    expect(normalizeChange(wireChange({ outOfDate: true })).outOfDate).toBe(true);
    expect(normalizeChange(wireChange({ status: 'Rejected', outOfDate: true })).outOfDate).toBe(false);
  });

  it('reads PascalCase too and server texts as code+text', () => {
    const c = normalizeChange({ Id: 'x', Status: 'Pending', Version: '3', CanApprove: 'true', WhyYou: { code: 'why.one', text: 'One approval', params: { n: 1, bad: {} } } });
    expect(c).toMatchObject({ id: 'x', version: 3, status: 'waiting', can: { approve: true } });
    expect(c.whyYou).toEqual({ code: 'why.one', text: 'One approval', params: { n: 1 } });
    expect(normalizeServerText('plain')).toEqual({ code: '', text: 'plain' });
    expect(normalizeServerText('')).toBeNull();
    expect(normalizeServerText(42)).toBeNull();
  });

  it('parses stream frames and ignores the rest', () => {
    expect(parseStreamEvent('changeset', '12', '{"type":"vetoable.changeset.approved","changeSetId":"a","version":3}')).toEqual({ kind: 'change', seq: 12, type: 'vetoable.changeset.approved', changeSetId: 'a', version: 3 });
    expect(parseStreamEvent('changeset', '1', '{}')).toBeNull();
    expect(parseStreamEvent('ready', '40', '{}')).toEqual({ kind: 'ready', seq: 40 });
    expect(parseStreamEvent('run', '', '{"runId":"r1"}')).toEqual({ kind: 'run', runId: 'r1' });
    expect(parseStreamEvent('run', '', '{}')).toBeNull();
    expect(parseStreamEvent('resync', '', '{"reason":"unknown-cursor"}')).toEqual({ kind: 'resync', reason: 'unknown-cursor' });
    expect(parseStreamEvent('resync', '', '')).toEqual({ kind: 'resync', reason: 'too-far-behind' });
    expect(parseStreamEvent('evicted', '', '')).toEqual({ kind: 'evicted' });
    expect(parseStreamEvent('ping', '', '')).toBeNull();
  });

  it('ETag and paths', () => {
    expect(versionOfETag('"v12"')).toBe(12);
    expect(versionOfETag('W/"v3"')).toBe(3);
    expect(versionOfETag('nope')).toBeNull();
    expect(fillPath('/a/{id}', { id: 'x y' })).toBe('/a/x%20y');
    expect(() => fillPath('/a/{id}')).toThrow(/Missing path parameter/);
  });
});

describe('the cache by id and version (U2)', () => {
  it('a smaller version never overwrites a bigger one, whatever order answers arrive in', () => {
    // Seeded random orders: the last word is always the biggest version.
    let seed = 20261209;
    const rand = () => ((seed = (seed * 1103515245 + 12345) % 2 ** 31) / 2 ** 31);
    for (let round = 0; round < 200; round++) {
      const cache = new ChangeCache();
      const versions = Array.from({ length: 1 + Math.floor(rand() * 8) }, () => 1 + Math.floor(rand() * 20));
      const seen: number[] = [];
      cache.subscribe(ID, (c) => c && seen.push(c.version));
      for (const v of versions) cache.put(normalizeChange(wireChange({ version: v })));
      expect(cache.get(ID)!.version, `seed round ${round}: ${versions.join(',')}`).toBe(Math.max(...versions));
      for (let i = 1; i < seen.length; i++) expect(seen[i]!).toBeGreaterThanOrEqual(seen[i - 1]!);
    }
  });

  it('the same version replaces (rights may change without a new version); forget tells the windows', () => {
    const cache = new ChangeCache();
    const got: unknown[] = [];
    const off = cache.subscribe(ID, (c) => got.push(c?.can.approve ?? null));
    cache.put(normalizeChange(wireChange({ canApprove: true })));
    cache.put(normalizeChange(wireChange({ canApprove: false })));
    cache.forget(ID);
    expect(got).toEqual([true, false, null]);
    expect(cache.isGone(ID)).toBe(true);
    expect(cache.watched()).toEqual([ID]);
    off();
    expect(cache.watched()).toEqual([]);
  });
});

describe('requests', () => {
  it('lists a page with view, status, cursor and limit; items go through the cache', async () => {
    const fetch = fakeFetch(() => json({ items: [wireChange(), wireChange({ id: ID2 })], next: 'c2' }));
    const c = new VetoableClient({ fetch, baseUrl: '/api/vetoable/' });
    const page = await c.listChangeSets({ view: 'all', status: ['Pending'], limit: 2, cursor: 'c1' });
    expect(page.next).toBe('c2');
    expect(page.items.map((i) => i.id)).toEqual([ID, ID2]);
    expect(c.changes.get(ID2)).toBeDefined();
    const u = fetch.calls[0]!.url;
    expect(u.pathname).toBe('/api/vetoable/changesets');
    expect(Object.fromEntries(u.searchParams)).toEqual({ view: 'all', status: 'Pending', limit: '2', cursor: 'c1' });
    expect(fetch.calls[0]!.headers.get('X-Vetoable-Request')).toBeNull(); // reads do not need it
  });

  it('a decision sends CSRF and If-Match and keeps the answer', async () => {
    const server = fakeServer([wireChange({ version: 5 })]);
    const c = new VetoableClient({ fetch: server.fetch });
    const after = await c.approve(ID, 5);
    expect(after.status).toBe('approved');
    expect(c.changes.get(ID)!.version).toBe(6);
    const req = server.fetch.calls[0]!;
    expect(req.headers.get('X-Vetoable-Request')).toBe('1');
    expect(req.headers.get('If-Match')).toBe('"v5"');
  });

  it('412: nothing was done, the cache holds the change as it is now, the error says moved on', async () => {
    const server = fakeServer([wireChange({ version: 7, status: 'Approved', canApprove: false })]);
    const c = new VetoableClient({ fetch: server.fetch });
    const err = await c.approve(ID, 6).catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect((err as ApiError).movedOn).toBe(true);
    expect((err as ApiError).code).toBe('version-mismatch');
    expect(c.changes.get(ID)).toMatchObject({ version: 7, status: 'approved' });
  });

  it('a failed decision tells the lists too (they may show the old state)', async () => {
    const server = fakeServer([wireChange({ version: 7, status: 'Approved', canApprove: false })]);
    const c = new VetoableClient({ fetch: server.fetch });
    const lists = vi.fn();
    const off = c.onListsChanged(lists);
    await c.approve(ID, 6).catch(() => undefined);
    await vi.waitFor(() => expect(lists).toHaveBeenCalledTimes(1));
    off();
    c.close();
  });

  it('409, 403 and 422 re-read the change; 404 forgets it', async () => {
    for (const status of [409, 403, 422]) {
      let n = 0;
      const fetch = fakeFetch((r) => (r.method === 'POST' ? problem(status, 'conflict') : json(wireChange({ version: 9 + n++ }))));
      const c = new VetoableClient({ fetch });
      await expect(c.withdraw(ID, 1)).rejects.toBeInstanceOf(ApiError);
      expect(c.changes.get(ID)!.version).toBe(9);
    }
    const fetch = fakeFetch(() => problem(404, 'not-found'));
    const c = new VetoableClient({ fetch });
    await expect(c.apply(ID, 1)).rejects.toMatchObject({ status: 404 });
    expect(c.changes.isGone(ID)).toBe(true);
  });

  it('take back answers the new change and re-reads the applied one', async () => {
    const fetch = fakeFetch((r) =>
      r.method === 'POST' ? json(wireChange({ id: ID2, revertOf: ID })) : json(wireChange({ status: 'Reverted', version: 4 })),
    );
    const c = new VetoableClient({ fetch });
    const created = await c.revert(ID, 3);
    expect(created.id).toBe(ID2);
    await vi.waitFor(() => expect(c.changes.get(ID)?.status).toBe('taken-back'));
  });

  it('errors carry a code even without one from the server', async () => {
    const codes: string[] = [];
    for (const [status, body] of [[401, null], [403, null], [404, null], [409, null], [412, null], [429, null], [503, null], [418, null], [400, { code: 'bad-request' }]] as const) {
      const c = new VetoableClient({ fetch: fakeFetch(() => json(body, { status })) });
      const e = (await c.getChangeSet(ID).catch((x: unknown) => x)) as ApiError;
      codes.push(e.code);
    }
    expect(codes).toEqual(['unauthenticated', 'forbidden', 'not-found', 'conflict', 'version-mismatch', 'too-many-requests', 'server', 'http-error', 'bad-request']);
  });

  it('no answer at all is a network error; a body that is not JSON is no body', async () => {
    const c = new VetoableClient({ fetch: (() => Promise.reject(new TypeError('offline'))) as typeof fetch });
    await expect(c.getChangeSet(ID)).rejects.toMatchObject({ code: 'network', status: 0 });
    const c2 = new VetoableClient({ fetch: fakeFetch(() => new Response('<html>', { status: 502 })) });
    await expect(c2.getChangeSet(ID)).rejects.toMatchObject({ code: 'server', problem: { title: 'HTTP 502' } });
  });

  it('token sign-in: Bearer on each request, one fresh token after a 401, then the error', async () => {
    let tokens = 0;
    let answers = [problem(401, 'unauthenticated'), json(wireChange())];
    const fetch = fakeFetch(() => answers.shift()!);
    const c = new VetoableClient({ fetch, auth: { token: () => `t${++tokens}` } });
    await c.getChangeSet(ID);
    expect(fetch.calls.map((r) => r.headers.get('Authorization'))).toEqual(['Bearer t1', 'Bearer t2']);
    answers = [problem(401, 'unauthenticated'), problem(401, 'unauthenticated')];
    await expect(c.getChangeSet(ID)).rejects.toMatchObject({ code: 'unauthenticated' });
    // Cookies: no retry, no Authorization.
    const f2 = fakeFetch(() => problem(401, 'unauthenticated'));
    await expect(new VetoableClient({ fetch: f2 }).getChangeSet(ID)).rejects.toBeInstanceOf(ApiError);
    expect(f2.calls).toHaveLength(1);
    expect(f2.calls[0]!.headers.get('Authorization')).toBeNull();
  });

  it('meta: null while the server does not have it, cached once it does', async () => {
    const none = new VetoableClient({ fetch: fakeFetch(() => problem(404, 'not-found')) });
    expect(await none.meta()).toBeNull();
    const fetch = fakeFetch(() =>
      json({ apiVersion: '0.1.0', features: { events: true, chat: true }, me: { id: 'priya', name: 'Priya Raman', kind: 'person', staff: true }, can: { readAudit: true, viewAgentRuns: false, administer: false, viewReviewRecord: false, rights: { 'trial.create': false } }, seam: 1, seamLevel: 1, packages: [{ id: 'pro', name: 'Vetoable Pro', version: '1.0.0', features: ['lessons'], rights: ['lessons.manage'] }], extensions: [{ id: 'lessons', title: 'Lessons', group: 'admin', script: '/lessons/x.js', element: 'lessons-page', right: null, cardSource: null, cardElement: null }] }),
    );
    const c = new VetoableClient({ fetch });
    expect(await c.meta()).toEqual({
      apiVersion: '0.1.0',
      features: { events: true, chat: true },
      me: { id: 'priya', name: 'Priya Raman', kind: 'person', staff: true },
      can: { readAudit: true, viewAgentRuns: false, administer: false, viewReviewRecord: false, viewSettings: false, rights: { 'trial.create': false } },
      seam: 1,
      seamLevel: 1,
      packages: [{ id: 'pro', name: 'Vetoable Pro', version: '1.0.0', features: ['lessons'], rights: ['lessons.manage'] }],
      extensions: [{ id: 'lessons', title: 'Lessons', group: 'admin', script: '/lessons/x.js', element: 'lessons-page', right: null, cardSource: null, cardElement: null }],
    });
    await c.meta();
    expect(fetch.calls).toHaveLength(1);
    const broken = new VetoableClient({ fetch: fakeFetch(() => problem(500, 'unavailable')) });
    await expect(broken.meta()).rejects.toBeInstanceOf(ApiError);
  });

  it('one shared client per base URL; configure starts afresh', () => {
    expect(getClient()).toBe(getClient('/vetoable'));
    expect(getClient('/other')).not.toBe(getClient());
    const before = getClient();
    configure({ pollMs: 1000 });
    expect(getClient()).not.toBe(before);
    configure({});
  });
});

class FakeES implements EventSourceLike {
  static all: FakeES[] = [];
  readyState = 0;
  onopen: ((ev: Event) => unknown) | null = null;
  onerror: ((ev: Event) => unknown) | null = null;
  listeners = new Map<string, (ev: MessageEvent) => void>();
  constructor(readonly url: string) {
    FakeES.all.push(this);
  }
  addEventListener(type: string, l: (ev: MessageEvent) => void) {
    this.listeners.set(type, l);
  }
  close() {
    this.readyState = 2;
  }
  emit(type: string, data: unknown, id = '') {
    this.listeners.get(type)?.(new MessageEvent(type, { data: typeof data === 'string' ? data : JSON.stringify(data), lastEventId: id }));
  }
}

describe('live updates (the contract of /vetoable/events)', () => {
  const metaOn = (version: () => number) =>
    fakeFetch((r) =>
      r.url.pathname.endsWith('/meta')
        ? json({ apiVersion: '0.1.0', features: { events: true }, me: null })
        : json(wireChange({ id: r.url.pathname.split('/').pop()!, version: version() })),
    );

  it('polls until ready; on ready re-reads what is shown; a newer changeset re-reads that change, an older one does not', async () => {
    FakeES.all = [];
    let version = 1;
    const fetch = metaOn(() => version);
    const c = new VetoableClient({ fetch, eventSource: (u) => new FakeES(u) });
    await c.getChangeSet(ID);
    const seen: number[] = [];
    const lists = vi.fn();
    const offW = c.watch(ID, (x) => x && seen.push(x.version));
    const offL = c.onListsChanged(lists);
    expect(c.connection).toBe('connecting');
    await vi.waitFor(() => expect(FakeES.all).toHaveLength(1));
    expect(FakeES.all[0]!.url).toBe('/vetoable/events');
    version = 2;
    FakeES.all[0]!.emit('ready', {}, '100');
    await vi.waitFor(() => expect(seen).toEqual([2])); // snapshot after ready
    expect(c.connection).toBe('open');
    version = 3;
    FakeES.all[0]!.emit('changeset', { type: 'vetoable.changeset.approved', changeSetId: ID, version: 3 }, '101');
    await vi.waitFor(() => expect(seen).toEqual([2, 3]));
    const reads = fetch.calls.length;
    FakeES.all[0]!.emit('changeset', { type: 'vetoable.changeset.approved', changeSetId: ID, version: 2 }, '102');
    await vi.waitFor(() => expect(lists).toHaveBeenCalled());
    expect(fetch.calls.length).toBe(reads); // older: no re-read
    version = 4;
    FakeES.all[0]!.emit('resync', { reason: 'too-far-behind' }, '103');
    await vi.waitFor(() => expect(seen).toEqual([2, 3, 4]));
    offW();
    offL();
    c.close();
  });

  it('the first ready tells the lists even when no change is shown: the stream starts "from now" (an empty inbox)', async () => {
    FakeES.all = [];
    const c = new VetoableClient({ fetch: metaOn(() => 1), eventSource: (u) => new FakeES(u) });
    const lists = vi.fn();
    const offL = c.onListsChanged(lists);
    await vi.waitFor(() => expect(FakeES.all).toHaveLength(1));
    expect(FakeES.all[0]!.url).toBe('/vetoable/events'); // no cursor: from now, so the read after ready covers the gap
    FakeES.all[0]!.emit('ready', {}, '100');
    await vi.waitFor(() => expect(lists).toHaveBeenCalled());
    offL();
    c.close();
  });

  it('a re-read after ready that fails for a passing reason is tried again; a 404 is not', async () => {
    FakeES.all = [];
    let failNext = 0;
    const fetch = fakeFetch((r) => {
      if (r.url.pathname.endsWith('/meta')) return json({ apiVersion: '0.1.0', features: { events: true }, me: null });
      const id = r.url.pathname.split('/').pop()!;
      if (id === ID2) return problem(404, 'not-found');
      if (failNext > 0) {
        failNext--;
        return problem(503, 'unavailable');
      }
      return json(wireChange({ id, version: 2 }));
    });
    const c = new VetoableClient({ fetch, eventSource: (u) => new FakeES(u) });
    const seen: number[] = [];
    const offW = c.watch(ID, (x) => x && seen.push(x.version));
    const offG = c.watch(ID2, () => undefined);
    await vi.waitFor(() => expect(FakeES.all).toHaveLength(1));
    const before = (id: string) => fetch.calls.filter((x) => x.url.pathname.endsWith(id)).length;
    const [a, b] = [before(ID), before(ID2)];
    failNext = 1; // the blip: the snapshot after ready gets one 503
    FakeES.all[0]!.emit('ready', {}, '100');
    await vi.waitFor(() => expect(before(ID)).toBe(a + 2), { timeout: 3000 }); // the 503, then the try again
    await vi.waitFor(() => expect(seen).toEqual([2]));
    await new Promise((r) => setTimeout(r, 700));
    expect(before(ID2)).toBe(b + 1); // gone is an answer, not a blip: read once
    offW();
    offG();
    c.close();
  });

  it('close() while a re-read sleeps in its backoff: no read after close', async () => {
    FakeES.all = [];
    let fail = false;
    const fetch = fakeFetch((r) => {
      if (r.url.pathname.endsWith('/meta')) return json({ apiVersion: '0.1.0', features: { events: true }, me: null });
      return fail ? problem(503, 'unavailable') : json(wireChange({ id: r.url.pathname.split('/').pop()!, version: 2 }));
    });
    const c = new VetoableClient({ fetch, eventSource: (u) => new FakeES(u) });
    const off = c.watch(ID, () => undefined);
    await vi.waitFor(() => expect(FakeES.all).toHaveLength(1));
    const reads = () => fetch.calls.filter((x) => x.url.pathname.endsWith(ID)).length;
    fail = true;
    const before = reads();
    FakeES.all[0]!.emit('ready', {}, '100');
    await vi.waitFor(() => expect(reads()).toBe(before + 1)); // the 503; the loop now sleeps 500 ms
    c.close();
    await new Promise((r) => setTimeout(r, 800));
    expect(reads()).toBe(before + 1);
    off();
  });

  it('a changeset for a change shown but not yet read is read; the event itself is never taken as data (U3)', async () => {
    FakeES.all = [];
    const fetch = metaOn(() => 5);
    const c = new VetoableClient({ fetch, eventSource: (u) => new FakeES(u) });
    const seen: unknown[] = [];
    c.watch(ID2, (x) => seen.push(x?.status));
    await vi.waitFor(() => expect(FakeES.all).toHaveLength(1));
    FakeES.all[0]!.emit('changeset', { type: 'vetoable.changeset.rejected', changeSetId: ID2, version: 5, status: 'Rejected', canApprove: true }, '7');
    await vi.waitFor(() => expect(seen).toEqual(['waiting'])); // what the server answered, not what the event said
    c.close();
  });

  it('without /meta it still tries the stream; while it is not ready, polls; when it gives up, keeps polling', async () => {
    vi.useFakeTimers();
    FakeES.all = [];
    let version = 1;
    const fetch = fakeFetch((r) => (r.url.pathname.endsWith('/meta') ? problem(404, 'not-found') : json(wireChange({ version }))));
    const c = new VetoableClient({ fetch, pollMs: 1000, eventSource: (u) => new FakeES(u) });
    const seen: number[] = [];
    c.watch(ID, (x) => x && seen.push(x.version));
    await vi.advanceTimersByTimeAsync(10);
    expect(FakeES.all).toHaveLength(1);
    version = 2;
    await vi.advanceTimersByTimeAsync(1000);
    expect(seen).toContain(2);
    for (let i = 0; i < 8; i++) {
      FakeES.all.at(-1)!.readyState = 2;
      FakeES.all.at(-1)!.onerror?.(new Event('error'));
      await vi.advanceTimersByTimeAsync(10_000);
    }
    expect(c.connection).toBe('polling');
    version = 3;
    await vi.advanceTimersByTimeAsync(1000);
    expect(seen).toContain(3);
    c.close();
  });

  it('meta saying events are off: no stream at all, polling', async () => {
    FakeES.all = [];
    const fetch = fakeFetch((r) => (r.url.pathname.endsWith('/meta') ? json({ apiVersion: '1', features: { events: false }, me: null }) : json(wireChange())));
    const c = new VetoableClient({ fetch, eventSource: (u) => new FakeES(u) });
    c.onListsChanged(() => undefined);
    await vi.waitFor(() => expect(fetch.calls.some((x) => x.url.pathname.endsWith('/meta'))).toBe(true));
    await new Promise((r) => setTimeout(r, 20));
    expect(FakeES.all).toHaveLength(0);
    expect(c.connection).toBe('polling');
    c.close();
  });

  it('evicted: closes for good and polls; offline and online are reported; the last window away closes it', async () => {
    vi.useFakeTimers();
    FakeES.all = [];
    const fetch = metaOn(() => 1);
    const c = new VetoableClient({ fetch, eventSource: (u) => new FakeES(u) });
    const states: string[] = [];
    c.onConnection((s) => states.push(s));
    const off = c.onListsChanged(() => undefined);
    await vi.advanceTimersByTimeAsync(10);
    const es = FakeES.all[0]!;
    es.emit('ready', {}, '1');
    es.emit('evicted', {});
    expect(es.readyState).toBe(2);
    expect(c.connection).toBe('polling');
    window.dispatchEvent(new Event('offline'));
    window.dispatchEvent(new Event('online'));
    expect(states).toEqual(expect.arrayContaining(['open', 'polling', 'offline']));
    off();
    await vi.advanceTimersByTimeAsync(1500);
    expect(FakeES.all).toHaveLength(1); // not reopened after eviction
  });
});
