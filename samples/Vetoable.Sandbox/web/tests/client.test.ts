import { describe, expect, it, vi } from 'vitest';
import { ApiError, HttpSandboxApi, MOVED_ON, SERVER_BROKE, SLOW_DOWN, plainWords } from '../src/api/client';
import { normalizeChangeSet, normalizeStatus } from '../src/api/normalize';

type Call = { url: string; init: RequestInit };

function fakeFetch(responses: { status: number; body?: unknown }[]) {
  const calls: Call[] = [];
  const fn = vi.fn(async (url: RequestInfo | URL, init?: RequestInit) => {
    calls.push({ url: String(url), init: init ?? {} });
    const r = responses.shift() ?? { status: 200, body: {} };
    return new Response(r.body === undefined ? '' : JSON.stringify(r.body), { status: r.status });
  });
  return { fn: fn as unknown as typeof fetch, calls };
}
const headers = (c: Call) => c.init.headers as Record<string, string>;

describe('HttpSandboxApi', () => {
  it('approve posts to the library endpoint with X-Sandbox-As and the CSRF header', async () => {
    const f = fakeFetch([{ status: 200, body: {} }]);
    const api = new HttpSandboxApi({ fetch: f.fn, base: '' });
    await api.approve('cs 1', 'nora', 3);
    expect(f.calls[0]!.url).toBe('/vetoable/changesets/cs%201/approve');
    expect(f.calls[0]!.init.method).toBe('POST');
    expect(headers(f.calls[0]!)['X-Sandbox-As']).toBe('nora');
    expect(headers(f.calls[0]!)['X-Requested-With']).toBe('vetoable-sandbox');
    expect(headers(f.calls[0]!)['X-Vetoable-Request']).toBe('1'); // the library's CSRF header too (ADR 0015 §4)
    expect(headers(f.calls[0]!)['If-Match']).toBe('"v3"'); // the version the person saw (ADR 0015 §5)
    expect(f.calls[0]!.init.credentials).toBe('same-origin');
  });

  it('maps every action to its endpoint', async () => {
    const f = fakeFetch([]);
    const api = new HttpSandboxApi({ fetch: f.fn, base: '/x' });
    await api.reject('a', 'marcus', 'no', 2);
    await api.withdraw('a', 'priya', 2);
    await api.takeBack('a', 'priya', null);
    await api.fileComplaint({ orderId: 10248, amount: 48.9, text: 't' });
    await api.meanwhile(10248, 20);
    await api.tamper();
    await api.breakTrick();
    await api.breakReveal();
    await api.order(10249);
    await api.orderHistory(10249);
    await api.agentRun('7');
    await api.snippets();
    await api.changeset('a');
    await api.verify();
    await api.agentModel();
    await api.changesetForAgent('a');
    await api.reset();
    await api.getState();
    expect(f.calls.map((c) => `${c.init.method} ${c.url}`)).toEqual([
      'POST /x/vetoable/changesets/a/reject',
      'POST /x/vetoable/changesets/a/withdraw',
      'POST /x/vetoable/changesets/a/revert',
      'POST /x/sandbox/complaints',
      'POST /x/sandbox/meanwhile',
      'POST /x/sandbox/tamper',
      'POST /x/sandbox/break/trick',
      'POST /x/sandbox/break/reveal',
      'GET /x/sandbox/orders/10249',
      'GET /x/sandbox/orders/10249/history',
      'GET /x/sandbox/agents/runs/7',
      'GET /x/sandbox/snippets',
      'GET /x/vetoable/changesets/a',
      'GET /x/sandbox/verify',
      'GET /x/sandbox/agent/model',
      'GET /x/sandbox/changesets/a/agent',
      'POST /x/sandbox/reset',
      'GET /x/sandbox/state',
    ]);
    expect(JSON.parse(String(f.calls[0]!.init.body))).toEqual({ reason: 'no' });
    expect(JSON.parse(String(f.calls[4]!.init.body))).toEqual({ orderId: 10248, amount: 20 });
    expect(headers(f.calls[13]!)['X-Requested-With']).toBeUndefined(); // GET needs no CSRF header
  });

  it('a 403 problem keeps the server detail for the screen', async () => {
    const f = fakeFetch([{ status: 403, body: { title: 'Forbidden', detail: 'An author cannot approve their own change.' } }]);
    const api = new HttpSandboxApi({ fetch: f.fn });
    const err = await api.approve('a', 'priya', 1).catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect((err as ApiError).status).toBe(403);
    expect((err as ApiError).display).toBe('An author cannot approve their own change.');
  });

  it('429 and 5xx become human lines', async () => {
    const f = fakeFetch([{ status: 429, body: {} }, { status: 500, body: { detail: 'stack trace…' } }]);
    const api = new HttpSandboxApi({ fetch: f.fn });
    const spy = vi.spyOn(console, 'error').mockImplementation(() => {});
    expect(((await api.verify().catch((e: unknown) => e)) as ApiError).display).toBe(SLOW_DOWN);
    expect(((await api.verify().catch((e: unknown) => e)) as ApiError).display).toBe(SERVER_BROKE);
    spy.mockRestore();
  });

  it('session: 201 with the server shape', async () => {
    const f = fakeFetch([{ status: 201, body: { cellId: 'c1', created: true, expired: true, idleMinutes: 60, currency: 'USD', people: [{ id: 'nora', name: 'Nora Lind', role: 'Store manager', mayApprove: true }] } }]);
    const s = await new HttpSandboxApi({ fetch: f.fn }).createSession();
    expect(s).toMatchObject({ cellId: 'c1', created: true, expired: true, currency: 'USD' });
    expect(s.people[0]).toEqual({ id: 'nora', name: 'Nora Lind', role: 'Store manager', mayApprove: true });
  });

  it('complaintId comes back as a number and is kept as a string', async () => {
    const f = fakeFetch([{ status: 202, body: { complaintId: 7 } }]);
    expect(await new HttpSandboxApi({ fetch: f.fn }).fileComplaint({ orderId: 10249, amount: 49.9, text: 'x' })).toEqual({ complaintId: '7' });
  });

  it('410 Gone: creates a fresh session, reports it, retries once', async () => {
    const f = fakeFetch([{ status: 410 }, { status: 200, body: { cellId: 'new' } }, { status: 200, body: { cellId: 'new', orders: [], lastEventId: 0 } }]);
    const onExpired = vi.fn();
    const api = new HttpSandboxApi({ fetch: f.fn, onExpired });
    const s = await api.getState();
    expect(s.cellId).toBe('new');
    expect(onExpired).toHaveBeenCalledTimes(1);
    expect(f.calls.map((c) => c.url)).toEqual(['/sandbox/state', '/sandbox/session', '/sandbox/state']);
  });

  it('QA M3: says why the old session is gone: 410 with reason, and 401 after a restart', async () => {
    const restarted = fakeFetch([{ status: 410, body: { reason: 'restarted' } }, { status: 200, body: {} }, { status: 200, body: { cellId: 'n' } }]);
    const onA = vi.fn();
    await new HttpSandboxApi({ fetch: restarted.fn, onExpired: onA }).getState();
    expect(onA).toHaveBeenCalledWith('restarted');
    const noCookie = fakeFetch([{ status: 401 }, { status: 200, body: {} }, { status: 200, body: { cellId: 'n' } }]);
    const onB = vi.fn();
    await new HttpSandboxApi({ fetch: noCookie.fn, onExpired: onB }).getState();
    expect(onB).toHaveBeenCalledWith('restarted');
    const idle = fakeFetch([{ status: 410, body: { reason: 'expired' } }, { status: 200, body: {} }, { status: 200, body: { cellId: 'n' } }]);
    const onC = vi.fn();
    await new HttpSandboxApi({ fetch: idle.fn, onExpired: onC }).getState();
    expect(onC).toHaveBeenCalledWith('expired');
  });

  it('F2: every answer\'s X-Sandbox-Cell is reported, so the app can see it moved to another cell', async () => {
    const seen: string[] = [];
    const fn = (async () => new Response(JSON.stringify({ cellId: 'b', orders: [] }), { status: 200, headers: { 'X-Sandbox-Cell': 'b' } })) as unknown as typeof fetch;
    await new HttpSandboxApi({ fetch: fn, onCell: (id) => seen.push(id) }).getState();
    expect(seen).toEqual(['b']);
  });

  it('one session at a time: a read that meets 401 while the start is making the session joins it, never makes a second cell', async () => {
    let release!: () => void;
    const gate = new Promise<void>((r) => (release = r));
    const calls: string[] = [];
    const fn = (async (url: RequestInfo | URL, init?: RequestInit) => {
      const path = String(url);
      calls.push(`${init?.method ?? 'GET'} ${path}`);
      if (path.endsWith('/sandbox/session')) {
        await gate; // the start's session is still on its way
        return new Response(JSON.stringify({ cellId: 'one' }), { status: 201 });
      }
      return calls.filter((c) => c.startsWith('GET')).length === 1
        ? new Response(JSON.stringify({ status: 401 }), { status: 401 }) // no cookie yet
        : new Response(JSON.stringify({ cellId: 'one', orders: [] }), { status: 200 });
    }) as unknown as typeof fetch;
    const api = new HttpSandboxApi({ fetch: fn, base: '' });
    const start = api.createSession();
    const early = api.getState(); // e.g. a focus check before the session exists
    await new Promise((r) => setTimeout(r, 10));
    release();
    await Promise.all([start, early]);
    expect(calls.filter((c) => c === 'POST /sandbox/session')).toHaveLength(1);
  });

  it('410 twice does not loop', async () => {
    const f = fakeFetch([{ status: 410 }, { status: 200, body: {} }, { status: 410 }]);
    const api = new HttpSandboxApi({ fetch: f.fn });
    await expect(api.getState()).rejects.toBeInstanceOf(ApiError);
    expect(f.calls).toHaveLength(3);
  });

  it('network failure is an ApiError with status 0', async () => {
    const api = new HttpSandboxApi({ fetch: (() => Promise.reject(new TypeError('offline'))) as unknown as typeof fetch });
    const err = (await api.verify().catch((e: unknown) => e)) as ApiError;
    expect(err.status).toBe(0);
    expect(err.display).toBe(SERVER_BROKE);
  });
});

describe('normalize', () => {
  it('maps internal status words to screen words', () => {
    expect(normalizeStatus('Merged')).toBe('applied');
    expect(normalizeStatus('Pending')).toBe('waiting');
    expect(normalizeStatus('Reverted')).toBe('taken-back');
    expect(normalizeStatus('taken back')).toBe('taken-back');
    expect(normalizeStatus('expired')).toBe('expired');
    expect(normalizeStatus('failed')).toBe('failed');
    expect(normalizeStatus('Quarantined')).toBe('quarantined'); // unknown: shown as it came
  });

  it('accepts PascalCase server JSON', () => {
    const cs = normalizeChangeSet({
      Id: 'x', Title: 'Refund', Status: 'Pending', RequiredApprovals: 2,
      Approvals: [{ By: 'nora', At: '2026-12-08T00:00:00Z' }],
      Author: { Id: 'priya', Name: 'Northwind Assistant for Priya Raman', ViaAssistant: true },
      Records: [{ Entity: 'Refund', Key: null, Fields: [{ Field: 'Amount', Kind: 'money', Before: null, After: 48.9 }] }],
    });
    expect(cs.status).toBe('waiting');
    expect(cs.author.name).toBe('Priya Raman');
    expect(cs.approvals[0]!.name).toBe('Nora');
    expect(cs.records[0]!.label).toBe('Refund (new)');
    expect(cs.records[0]!.fields[0]!.after).toBe(48.9);
  });
});

describe('plain words for library messages', () => {
  it('never shows "ChangeSet" or an id to a visitor', () => {
    expect(plainWords('The author may not decide on own ChangeSet.')).toBe("The person who asked for a change can't approve it — not even through an assistant.");
    expect(plainWords('priya may not take back 19981f89-0ef2-43d9-a6d4-5b5d07639401.')).toBe('Priya may not take back this change.');
    expect(plainWords('ChangeSet 19981f89-0ef2-43d9-a6d4-5b5d07639401 was already decided.')).toBe('change this change was already decided.');
    expect(new ApiError({ status: 403, title: 'Forbidden', detail: 'The author may not decide on own ChangeSet.' }).display).not.toMatch(/ChangeSet/);
  });
});

describe('sprint 6 API: CSRF header, If-Match, problem codes', () => {
  it('a decision without a known version sends no If-Match; every POST sends both CSRF headers', async () => {
    const f = fakeFetch([]);
    const api = new HttpSandboxApi({ fetch: f.fn });
    await api.takeBack('a', 'priya', null);
    await api.chat(10249, 'The vase arrived broken.');
    expect(headers(f.calls[0]!)['If-Match']).toBeUndefined();
    for (const c of f.calls) expect([headers(c)['X-Requested-With'], headers(c)['X-Vetoable-Request']]).toEqual(['vetoable-sandbox', '1']);
    expect(f.calls[1]!.url).toBe('/sandbox/chat');
  });

  it('412 version-mismatch: moved on, in plain words', async () => {
    const f = fakeFetch([{ status: 412, body: { title: 'Precondition Failed', status: 412, code: 'version-mismatch', detail: 'This change moved on since you saw it; nothing was done. Here is how it is now.', current: { version: 4 } } }]);
    const err = (await new HttpSandboxApi({ fetch: f.fn }).approve('a', 'nora', 3).catch((e: unknown) => e)) as ApiError;
    expect(err.code).toBe('version-mismatch');
    expect(err.movedOn).toBe(true);
    expect(err.display).toBe(MOVED_ON);
  });

  it.each([
    ['csrf-header-missing', 403, 'The page could not prove it is the sandbox itself (a security header was missing). Reload the page.'],
    ['not-found', 404, 'That change is not there any more, or you may not see it.'],
    ['unauthenticated', 401, 'This sandbox no longer knows who you are. Reload the page.'],
    ['conflict', 409, 'This change was already decided.'],
  ])('code %s has its own plain line', async (code, status, line) => {
    const f = fakeFetch([{ status, body: { title: 'x', status, code, detail: 'something technical about a ChangeSet' } }]);
    const err = (await new HttpSandboxApi({ fetch: f.fn }).withdraw('a', 'priya', 1).catch((e: unknown) => e)) as ApiError;
    expect(err.display).toBe(line);
  });

  it('forbidden, refused and bad-request keep the detail, in plain words', async () => {
    const f = fakeFetch([{ status: 422, body: { status: 422, code: 'refused', detail: 'Order 10249 was $612.30; $612.30 is already refunded.' } }]);
    const err = (await new HttpSandboxApi({ fetch: f.fn }).approve('a', 'nora', 1).catch((e: unknown) => e)) as ApiError;
    expect((err as ApiError).display).toBe('Order 10249 was $612.30; $612.30 is already refunded.');
  });
});
