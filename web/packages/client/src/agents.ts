// Reads for <vetoable-agents>. The profiles are for
// administrators; what an agent sees acting for me is for anyone, for someone else for administrators. The tools' answers
// stay byte for byte: never parsed, trimmed or reformatted here.
import type { Core } from './core.js';
import { arr, bool, get, isObj, normalizeServerText, num, str, strOrNull } from './normalize.js';
import { type AgentProfile, type AgentView } from './shapes.js';
import { endpoints } from './endpoints.js';

const strings = (v: unknown): string[] => arr(v).map((x) => str(x));
const stringsOrNull = (v: unknown): string[] | null => (Array.isArray(v) ? strings(v) : null);
/** Text exactly as sent. */
const raw = (v: unknown): string => (typeof v === 'string' ? v : '');

export function normalizeAgentProfile(v: unknown): AgentProfile {
  return { id: str(get(v, 'id')), name: str(get(v, 'name')) || str(get(v, 'id')).replace(/^agent:/i, ''), actions: strings(get(v, 'actions')), entities: stringsOrNull(get(v, 'entities')), source: str(get(v, 'source'), 'declared') };
}

export function normalizeAgentView(v: unknown): AgentView {
  const ceiling = get(v, 'ceiling');
  const rawOut = get(v, 'raw');
  const byEntity = get(rawOut, 'describeEntity');
  return {
    agent: str(get(v, 'agent')),
    agentName: str(get(v, 'agentName')) || str(get(v, 'agent')).replace(/^agent:/i, ''),
    profile: str(get(v, 'profile'), 'declared'),
    actingFor: str(get(v, 'actingFor')),
    actingForName: str(get(v, 'actingForName')) || str(get(v, 'actingFor')),
    modelHash: str(get(v, 'modelHash')),
    ceiling: { actions: strings(get(ceiling, 'actions')), entities: stringsOrNull(get(ceiling, 'entities')) },
    tools: strings(get(v, 'tools')),
    entities: arr(get(v, 'entities')).map((e) => ({
      name: str(get(e, 'name')),
      description: strOrNull(get(e, 'description')),
      readOnly: bool(get(e, 'readOnly')),
      fields: arr(get(e, 'fields')).map((f) => ({
        name: str(get(f, 'name')),
        description: strOrNull(get(f, 'description')),
        sensitive: bool(get(f, 'sensitive')),
        readOnly: bool(get(f, 'readOnly')),
      })),
      links: strings(get(e, 'links')),
    })),
    canPropose: arr(get(v, 'canPropose')).map((a) => ({
      action: str(get(a, 'action')),
      label: str(get(a, 'label'), str(get(a, 'action'))),
      approvals: get(a, 'approvals') == null ? null : num(get(a, 'approvals')),
    })),
    notVisible: arr(get(v, 'notVisible')).map((n) => ({
      name: str(get(n, 'name')),
      kind: str(get(n, 'kind'), 'entity'),
      reason: normalizeServerText(get(n, 'reason')) ?? { code: '', text: '' },
    })),
    raw: {
      describeModel: raw(get(rawOut, 'describeModel')),
      describeEntity: isObj(byEntity) ? Object.fromEntries(Object.entries(byEntity).map(([k, x]) => [k, raw(x)])) : {},
    },
  };
}

/** GET /agents: the profiles. 403 for anyone who is not an administrator. */
export async function listAgents(core: Core): Promise<AgentProfile[]> {
  const { body } = await core.transport.send(endpoints.listAgents);
  return arr(get(body, 'items')).map(normalizeAgentProfile);
}

/** GET /agents/{id}/view?for=: for "me" (default) or, for administrators, a person's id. */
export async function getAgentView(core: Core, id: string, forWhom?: string | null): Promise<AgentView> {
  const { body } = await core.transport.send(endpoints.getAgentView, { params: { id }, query: { for: forWhom ?? undefined } });
  return normalizeAgentView(body);
}
