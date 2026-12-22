// The client against openapi/vetoable.json (rule U6): every request it sends is an operation of the spec, with the
// spec's parameters and headers, and every fixture the component tests use is a valid answer. The contract against the
// running ASP.NET host (design §14) comes with the host-backed CI job; this test keeps the client and the file in step.
import { describe, expect, it } from 'vitest';
import spec from '../../../../openapi/vetoable.json';
import { VetoableClient } from '../src/client.js';
import { endpoints } from '../src/endpoints.js';
import { RESUME_QUERY } from '../src/shapes.js';
import { ID, fakeFetch, json, wireChange, type Recorded } from './fixtures.js';
import { check } from './schema.js';

type Param = { $ref?: string; name?: string; in?: string };
type Op = { operationId: string; parameters?: Param[]; responses: Record<string, unknown> };
const paths = spec.paths as unknown as Record<string, Record<string, Op>>;
const components = spec.components as unknown as { parameters: Record<string, Param & { schema?: { pattern?: string } }> };

const resolve = (p: Param): Param => (p.$ref ? components.parameters[p.$ref.split('/').pop()!]! : p);
const specPath = (def: { path: string }) => `/vetoable${def.path}`;

/** The spec operation a recorded request hits, by matching the path templates. */
function operationOf(req: Recorded): Op | undefined {
  for (const [template, ops] of Object.entries(paths)) {
    const re = new RegExp(`^${template.replace(/\{\w+\}/g, '[^/]+')}$`);
    if (re.test(req.url.pathname)) return ops[req.method.toLowerCase()];
  }
  return undefined;
}

describe('endpoints.ts mirrors the spec', () => {
  it.each(Object.entries(endpoints))('%s is that operation of the spec, with its CSRF and If-Match flags', (opId, def) => {
    const op = paths[specPath(def)]?.[def.method.toLowerCase()];
    expect(op, `${def.method} ${specPath(def)}`).toBeDefined();
    expect(op!.operationId).toBe(opId);
    const params = (op!.parameters ?? []).map(resolve);
    expect(params.some((p) => p.name === 'X-Vetoable-Request')).toBe('csrf' in def && def.csrf === true);
    expect(params.some((p) => p.name === 'If-Match')).toBe('ifMatch' in def && def.ifMatch === true);
  });

  it('covers every operation of the spec', () => {
    const inSpec = Object.values(paths).flatMap((ops) => Object.values(ops).map((o) => o.operationId));
    expect(Object.keys(endpoints).sort()).toEqual(inSpec.sort());
  });

});

describe('the shapes the windows rely on', () => {
  it('the stream takes the resume cursor in the query too, as the client sends it after a reopen', () => {
    const params = (paths['/vetoable/events']!.get!.parameters ?? []).map(resolve);
    expect(params.find((p) => p.name === RESUME_QUERY)?.in).toBe('query');
  });

  it('a record key goes in the query (it may hold "/")', () => {
    const params = (paths['/vetoable/records/{entity}/summary']!.get!.parameters ?? []).map(resolve);
    expect(params.find((p) => p.name === 'key')?.in).toBe('query');
  });
});

describe('what the client sends is what the spec accepts', () => {
  const answers = (req: Recorded): Response => {
    if (req.method === 'GET' && req.url.pathname === '/vetoable/changesets') return json({ items: [wireChange()], next: null });
    return json(wireChange({ version: 2 }), { headers: { ETag: '"v2"' } });
  };

  it('every call is a spec operation with known query parameters and the required headers', async () => {
    const fetch = fakeFetch(answers);
    const c = new VetoableClient({ fetch });
    await c.listChangeSets({ view: 'mine', status: ['Pending', 'Approved'], cursor: 'abc', limit: 20 });
    await c.listChangeSets({ view: 'waiting-for-me', status: ['Pending'] });
    await c.getChangeSet(ID);
    await c.approve(ID, 1);
    await c.approve(ID, 1, 'looks right');
    await c.reject(ID, 1, 'no');
    await c.withdraw(ID, 1);
    await c.apply(ID, 1);
    await c.propose('refunds.issue', { orderId: 10249, amount: 49.9 });

    const ifMatchPattern = new RegExp(components.parameters.IfMatch!.schema!.pattern!);
    for (const req of fetch.calls) {
      const op = operationOf(req);
      expect(op, `${req.method} ${req.url.pathname}`).toBeDefined();
      const params = (op!.parameters ?? []).map(resolve);
      for (const name of req.url.searchParams.keys()) expect(params.filter((p) => p.in === 'query').map((p) => p.name)).toContain(name);
      if (req.method === 'POST') expect(req.headers.get('X-Vetoable-Request')).toBe('1');
      const im = req.headers.get('If-Match');
      if (im !== null) {
        expect(params.map((p) => p.name)).toContain('If-Match');
        expect(im).toMatch(ifMatchPattern);
      }
    }
    // waiting-for-me never sends status (the spec says: not with waiting-for-me).
    expect(fetch.calls[1]!.url.searchParams.has('status')).toBe(false);
    expect(fetch.calls[0]!.url.searchParams.get('status')).toBe('Pending,Approved');
  });

  it('the decision request body is a DecisionRequest and the propose body a ProposeRequest', async () => {
    const fetch = fakeFetch(answers);
    const c = new VetoableClient({ fetch });
    await c.reject(ID, 3, 'not this one');
    await c.propose('refunds.issue', { orderId: 1 });
    const s = spec.components.schemas;
    expect(check(spec, s.DecisionRequest, fetch.calls[0]!.body)).toEqual([]);
    expect(check(spec, s.ProposeRequest, fetch.calls[1]!.body)).toEqual([]);
  });
});

describe('fixtures are valid answers', () => {
  const s = spec.components.schemas;
  it.each([
    ['pending, agent asked', wireChange()],
    ['two approvals, one given', wireChange({ requiredApprovals: 2, approvals: 1, decisions: [{ approverId: 'marcus', approverName: 'Marcus', decision: 'Approve', atUtc: '2026-12-09T10:01:00Z', reason: null, askedQuestions: 0, selfApprovalInDevelopment: false }] })],
    ['applied, take back offered', wireChange({ status: 'Applied', canApprove: false, canRevert: true, version: 4 })],
    ['stale', wireChange({ status: 'Stale', canApprove: false })],
  ])('PersonChangeSet: %s', (_, value) => {
    expect(check(spec, s.PersonChangeSet, value)).toEqual([]);
  });

  it('a page and a 412 problem', () => {
    expect(check(spec, s.ChangeSetPage, { items: [wireChange()], next: 'c1' })).toEqual([]);
    expect(
      check(spec, s.VersionMismatchProblem, { title: 't', status: 412, detail: 'd', code: 'version-mismatch', traceId: 'x', current: wireChange() }),
    ).toEqual([]);
  });

  it('the checker itself rejects a wrong shape', () => {
    expect(check(spec, s.PersonChangeSet, { ...wireChange(), status: 'Merged' })).not.toEqual([]);
    expect(check(spec, s.PersonChangeSet, { id: ID })).not.toEqual([]);
    expect(check(spec, s.ChangeSetPage, { items: 'no', next: null })).not.toEqual([]);
    expect(check(spec, { $ref: '#/components/schemas/Nope' }, {})).not.toEqual([]);
  });
});
