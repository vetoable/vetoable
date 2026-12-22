// The record and audit reads against openapi/vetoable.json.
import { describe, expect, it } from 'vitest';
import spec from '../../../../openapi/vetoable.json';
import { VetoableClient } from '../src/client.js';
import { memorySink } from '../src/export.js';
import { recordKey } from '../src/keys.js';
import { normalizeAuditEntry, normalizeVerify } from '../src/records.js';
import { ID, ID2, fakeFetch, json, problem, type Recorded } from './fixtures.js';
import { auditEntry, historyPage, summary, verifyBroken, verifyDiffers, verifyOk } from './records-fixtures.js';
import { check } from './schema.js';

type Param = { $ref?: string; name?: string; in?: string };
type Op = { operationId: string; parameters?: Param[] };
const merged = spec;
const specPaths = spec.paths as unknown as Record<string, Record<string, Op>>;
const specParams = spec.components.parameters as unknown as Record<string, Param>;
const schema = (name: string) => ({ $ref: `#/components/schemas/${name}` });
const resolve = (p: Param): Param => (p.$ref ? specParams[p.$ref.split('/').pop()!]! : p);

function operationOf(req: Recorded): Op | undefined {
  for (const [template, ops] of Object.entries(specPaths)) {
    if (new RegExp(`^${template.replace(/\{\w+\}/g, '[^/]+')}$`).test(req.url.pathname)) return ops[req.method.toLowerCase()];
  }
  return undefined;
}

const server = () =>
  fakeFetch((r) => {
    const p = r.url.pathname;
    if (p.endsWith('/summary')) return json(summary());
    if (p.endsWith('/history')) return json(historyPage(r.url.searchParams.get('cursor') ? null : 'h2'));
    if (p === '/vetoable/audit') return json({ items: [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved')], next: null });
    if (p === '/vetoable/audit/verify') return json(r.url.searchParams.get('changeSet') ? verifyOk() : verifyBroken());
    if (p === '/vetoable/audit/export')
      return new Response([JSON.stringify(auditEntry(1, 'Proposed')), JSON.stringify(auditEntry(2, 'Approved')), JSON.stringify({ verify: verifyOk(2), upToSeq: 2 }), ''].join('\n'), {
        headers: { 'Content-Type': 'application/x-ndjson' },
      });
    return problem(404, 'not-found');
  });

describe('fixtures are valid answers', () => {
  it.each([
    ['RecordSummary', summary()],
    ['RecordSummary', summary({ capped: true, lastChangeId: null, lastChangedAtUtc: null })],
    ['RecordHistoryPage', historyPage()],
    ['AuditPage', { items: [auditEntry(1, 'Proposed')], next: 'x' }],
    ['AuditPage', { items: [auditEntry(2, 'Approved', { masked: true, payloadJson: '{"Email":"***"}' })], next: null }],
    ['AuditVerifyResult', verifyOk()],
    ['AuditVerifyResult', verifyBroken()],
    ['AuditVerifyResult', verifyDiffers()],
  ])('%s', (name, value) => {
    expect(check(merged, schema(name), value)).toEqual([]);
  });
});

describe('record and audit reads', () => {
  it('send what the spec accepts: the key in the query, escaped; known parameters only', async () => {
    const fetch = server();
    const c = new VetoableClient({ fetch });
    const key = recordKey('a,b', 'c/d');
    const s = await c.recordSummary('UserRole', key);
    expect(s).toEqual({ entity: 'Order', key: '10249', waiting: 1, approved: 0, capped: false, lastChangeId: ID, lastChangedAt: '2026-12-09T10:00:00Z' });
    const page = await c.recordHistory('UserRole', key, { limit: 10 });
    await c.recordHistory('UserRole', key, { cursor: page.next });
    await c.listAudit({ changeSet: ID, record: 'Order:10249', actor: 'sam', from: '2026-12-01T00:00:00Z', to: '2026-12-10T00:00:00Z', limit: 200, cursor: 'c' });
    await c.verifyAudit(ID);
    await c.verifyAudit();
    await c.exportAudit({ from: '2026-12-01T00:00:00Z' }, memorySink());
    for (const req of fetch.calls) {
      const op = operationOf(req);
      expect(op, req.url.pathname).toBeDefined();
      const names = (op!.parameters ?? []).map(resolve).filter((p) => p.in === 'query').map((p) => p.name);
      for (const n of req.url.searchParams.keys()) expect(names, `${req.url.pathname} ?${n}`).toContain(n);
    }
    expect(fetch.calls[0]!.url.pathname).toBe('/vetoable/records/UserRole/summary');
    expect(fetch.calls[0]!.url.searchParams.get('key')).toBe('a\\,b,c/d');
    expect(fetch.calls.at(-1)!.headers.get('Accept')).toContain('application/x-ndjson');
  });

  it('history items go through the cache; audit entries and verify are read as sent', async () => {
    const c = new VetoableClient({ fetch: server() });
    const page = await c.recordHistory('Order', '10249');
    expect(page.next).toBe('h2');
    expect(page.items.map((i) => i.change.id)).toEqual([ID, ID2]);
    expect(c.changes.get(ID2)?.status).toBe('applied');
    expect(page.items[1]!.audit.map((a) => [a.seq, a.event])).toEqual([
      [2, 'Proposed'],
      [3, 'Approved'],
      [4, 'Applied'],
    ]);
    expect(page.items[1]!.audit.map((a) => a.masked)).toEqual([false, false, false]);
    expect(normalizeAuditEntry(auditEntry(5, 'Applied', { masked: true })).masked).toBe(true);
    // Each entry says by which rule its hash was taken (ADR 0029); one that says nothing is version 1.
    expect(normalizeAuditEntry(auditEntry(5, 'Applied')).hashVersion).toBe(2);
    expect(normalizeAuditEntry({ ...auditEntry(5, 'Applied'), hashVersion: undefined }).hashVersion).toBe(1);
    // A stored suggestion that is not what its entries say: the problem names the element, and no entry is broken.
    expect(normalizeVerify(verifyDiffers())).toMatchObject({ intact: false, firstBroken: null, problems: [{ code: 'suggestion-changed', element: 'diff', seq: 2 }] });
    expect(normalizeVerify(verifyBroken()).problems[0]!.element).toBeNull();
    expect(await c.verifyAudit()).toMatchObject({ intact: false, firstBroken: 3, problems: [{ code: 'entry-changed', seq: 3 }], entries: [{ state: 'ok' }, { state: 'broken' }, { state: 'unchecked' }] });
  });

  it('a record the person may not read is 404 (no badge)', async () => {
    const c = new VetoableClient({ fetch: fakeFetch(() => problem(404, 'not-found')) });
    await expect(c.recordSummary('Order', '1')).rejects.toMatchObject({ status: 404 });
  });
});
