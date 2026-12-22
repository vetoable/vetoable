// The agent-run reads against openapi/vetoable.json.
import { describe, expect, it } from 'vitest';
import spec from '../../../../openapi/vetoable.json';
import { VetoableClient } from '../src/client.js';
import { ID, fakeFetch, json, problem } from './fixtures.js';
import { RAW_RESULT, RUN, agentRun, runSummary } from './runs-fixtures.js';
import { check } from './schema.js';

type Param = { $ref?: string; name?: string; in?: string };
const merged = spec;
const specPaths = spec.paths as unknown as Record<string, Record<string, { parameters?: Param[] }>>;
const specParams = spec.components.parameters as unknown as Record<string, Param>;
const schema = (name: string) => ({ $ref: `#/components/schemas/${name}` });
const queryNames = (path: string) =>
  (specPaths[path]!.get!.parameters ?? []).map((p) => (p.$ref ? specParams[p.$ref.split('/').pop()!]! : p)).filter((p) => p.in === 'query').map((p) => p.name);

describe('agent runs', () => {
  it('fixtures are valid answers', () => {
    expect(check(merged, schema('AgentRunPage'), { items: [runSummary(), runSummary({ actingFor: null, kind: 'trigger', lastStep: null, proposed: [] })], next: 'c' })).toEqual([]);
    expect(check(merged, schema('AgentRun'), agentRun('n2'))).toEqual([]);
  });

  it('send what the spec accepts and read it as sent - a result byte for byte', async () => {
    const fetch = fakeFetch((r) => (r.url.pathname.endsWith('/runs') ? json({ items: [runSummary()], next: null }) : json(agentRun('n2'))));
    const c = new VetoableClient({ fetch });
    const page = await c.listAgentRuns({ mine: true, agent: 'agent:assistant', changeSet: ID, limit: 20, cursor: 'c1' });
    expect(page.items[0]).toEqual({
      id: RUN,
      agent: 'agent:assistant',
      agentName: 'Northwind Assistant',
      actingFor: 'sam',
      actingForName: 'Sam Ortiz',
      kind: 'chat',
      startedAt: '2026-12-09T10:00:00Z',
      updatedAt: '2026-12-09T10:00:09Z',
      steps: 7,
      lastStep: 'Proposed a refund of $86.40',
      proposed: [ID],
    });
    const run = await c.getAgentRun(RUN, { cursor: 'p2', limit: 50 });
    expect(run.next).toBe('n2');
    expect(run.steps.map((s) => s.kind)).toEqual(['message', 'call', 'result', 'call', 'proposed', 'refused', 'notice', 'message']);
    expect(run.steps[2]!.result).toBe(RAW_RESULT);
    expect(run.steps.map((s) => s.fullResultStored)).toEqual([false, false, true, false, false, false, false, false]);
    expect(run.steps[0]).toMatchObject({ role: 'user', name: null, changeSetId: null });
    expect(run.steps[4]!.changeSetId).toBe(ID);

    expect(fetch.calls[0]!.url.pathname).toBe('/vetoable/agents/runs');
    for (const n of fetch.calls[0]!.url.searchParams.keys()) expect(queryNames('/vetoable/agents/runs')).toContain(n);
    expect(fetch.calls[0]!.url.searchParams.get('mine')).toBe('true');
    expect(fetch.calls[1]!.url.pathname).toBe(`/vetoable/agents/runs/${encodeURIComponent(RUN)}`);
    for (const n of fetch.calls[1]!.url.searchParams.keys()) expect(queryNames('/vetoable/agents/runs/{id}')).toContain(n);
  });

  it('a run that is not this person’s is 404', async () => {
    const c = new VetoableClient({ fetch: fakeFetch(() => problem(404, 'not-found')) });
    await expect(c.getAgentRun('x')).rejects.toMatchObject({ status: 404 });
  });
});
