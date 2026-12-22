// Reads for the agent-run windows. A person sees the
// runs that acted for them; an agent operator sees every run. A step's result is exactly what the agent got back: kept as
// the server sent it, never parsed or reformatted here.
import type { Core } from './core.js';
import { arr, get, normalizePage, num, str, strOrNull } from './normalize.js';
import { type AgentRun, type AgentRunQuery, type AgentRunStep, type AgentRunSummary } from './shapes.js';
import { endpoints } from './endpoints.js';
import type { Page } from './types.js';

/** Text exactly as sent: a string stays as it is (no trimming, no "" → null). */
const raw = (v: unknown): string | null => (typeof v === 'string' ? v : null);

export function normalizeRunSummary(v: unknown): AgentRunSummary {
  return {
    id: str(get(v, 'id')),
    agent: str(get(v, 'agent')),
    agentName: str(get(v, 'agentName')) || str(get(v, 'agent')).replace(/^agent:/i, ''),
    actingFor: strOrNull(get(v, 'actingFor')),
    actingForName: strOrNull(get(v, 'actingForName')) ?? strOrNull(get(v, 'actingFor')),
    kind: str(get(v, 'kind'), 'chat'),
    startedAt: str(get(v, 'startedAtUtc')),
    updatedAt: str(get(v, 'updatedAtUtc')),
    steps: num(get(v, 'steps')),
    lastStep: strOrNull(get(v, 'lastStep')),
    proposed: arr(get(v, 'proposed')).map((x) => str(x)).filter(Boolean),
  };
}

export function normalizeRunStep(v: unknown): AgentRunStep {
  const role = str(get(v, 'role'));
  return {
    index: num(get(v, 'index')),
    kind: str(get(v, 'kind'), 'notice'),
    role: role === 'user' || role === 'assistant' ? role : null,
    text: raw(get(v, 'text')),
    name: strOrNull(get(v, 'name')),
    arguments: raw(get(v, 'arguments')),
    result: raw(get(v, 'result')),
    changeSetId: strOrNull(get(v, 'changeSetId')),
    at: strOrNull(get(v, 'atUtc')),
    fullResultStored: get(v, 'fullResultStored') === true,
  };
}

export async function listAgentRuns(core: Core, q: AgentRunQuery = {}): Promise<Page<AgentRunSummary>> {
  const { body } = await core.transport.send(endpoints.listAgentRuns, {
    query: { mine: q.mine === undefined ? undefined : String(q.mine), agent: q.agent, changeSet: q.changeSet, cursor: q.cursor ?? undefined, limit: q.limit },
  });
  return normalizePage(body, normalizeRunSummary);
}

/** One run and a page of its steps (up to 50). 404: not this person's run, or no such run. */
export async function getAgentRun(core: Core, id: string, page: { cursor?: string | null; limit?: number } = {}): Promise<AgentRun> {
  const { body } = await core.transport.send(endpoints.getAgentRun, { params: { id }, query: { cursor: page.cursor ?? undefined, limit: page.limit } });
  return { run: normalizeRunSummary(get(body, 'run')), steps: arr(get(body, 'steps')).map(normalizeRunStep), next: strOrNull(get(body, 'next')) };
}
