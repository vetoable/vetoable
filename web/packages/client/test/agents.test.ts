// The agents reads against openapi/vetoable.json.
import { describe, expect, it } from 'vitest';
import spec from '../../../../openapi/vetoable.json';
import { VetoableClient } from '../src/client.js';
import { fakeFetch, json, problem } from './fixtures.js';
import { DESCRIBE_MODEL, DESCRIBE_ORDER, agentSees, profiles } from './agents-fixtures.js';
import { check } from './schema.js';

const merged = spec;
const schema = (name: string) => ({ $ref: `#/components/schemas/${name}` });

describe('agents', () => {
  it('fixtures are valid answers', () => {
    expect(check(merged, schema('AgentList'), profiles())).toEqual([]);
    expect(check(merged, schema('AgentSees'), agentSees())).toEqual([]);
    expect(check(merged, schema('AgentSees'), agentSees({ agent: '*', profile: 'default', ceiling: { actions: [], entities: null } }))).toEqual([]);
    expect(check(merged, schema('AgentSees'), agentSees({ profile: 'other' }))).not.toEqual([]);
  });

  it('profiles and the view, read as sent; the tools answers byte for byte', async () => {
    const fetch = fakeFetch((r) => (r.url.pathname === '/vetoable/agents' ? json(profiles()) : json(agentSees())));
    const c = new VetoableClient({ fetch });
    const list = await c.listAgents();
    expect(list).toEqual([
      { id: 'agent:assistant', name: 'Northwind Assistant', actions: ['refunds.issue'], entities: ['Order', 'Customer', 'Refund', 'Complaint'], source: 'declared' },
      { id: '*', name: 'Any other agent', actions: [], entities: null, source: 'default' },
    ]);
    const v = await c.getAgentView('agent:assistant', 'priya');
    expect(v.raw.describeModel).toBe(DESCRIBE_MODEL);
    expect(v.profile).toBe('declared');
    expect(v.raw.describeEntity.Order).toBe(DESCRIBE_ORDER);
    expect(v.canPropose[0]).toEqual({ action: 'refunds.issue', label: 'Refund', approvals: null });
    expect(v.notVisible[2]).toEqual({ name: 'Customer.Email', kind: 'field', reason: { code: 'masked', params: { field: 'Email' }, text: 'Sensitive: it gets ***.' } });
    expect(v.entities[1]!.fields[0]).toEqual({ name: 'Email', description: null, sensitive: true, readOnly: true });
    expect(fetch.calls[1]!.url.pathname).toBe('/vetoable/agents/agent%3Aassistant/view');
    expect(fetch.calls[1]!.url.searchParams.get('for')).toBe('priya');
    await c.getAgentView('agent:assistant');
    expect(fetch.calls[2]!.url.searchParams.has('for')).toBe(false); // me: the server's default
  });

  it('not an administrator: 403 on the profiles', async () => {
    const c = new VetoableClient({ fetch: fakeFetch(() => problem(403, 'forbidden')) });
    await expect(c.listAgents()).rejects.toMatchObject({ status: 403 });
  });
});
