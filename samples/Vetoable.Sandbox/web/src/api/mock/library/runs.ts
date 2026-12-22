// The scripted assistant's work in the library's shapes: one run per complaint (AgentRun, its steps from the feed) and what
// the agent sees (AgentSees, from the mock's AGENT_MODEL).
import type { components } from '@vetoable/client';
import { AGENT_MODEL, REFUND_ACTION, type FeedRow } from '../data';
import type { MockStore } from '../store';
import { nameOf, type Person } from './http';
import { AGENT_NAME } from './wire';

type S = components['schemas'];
export const AGENT_ID = 'agent:assistant';

export interface Run {
  id: string;
  complaintId: number;
  startedAtUtc: string;
  updatedAtUtc: string;
  steps: S['AgentRunStep'][];
  proposed: string[];
}

/** A run's id: the cell and the complaint, so a new sandbox never answers an old run. */
export const runIdOf = (st: MockStore, complaintId: number): string => `chat:priya:${st.cell}-${complaintId}`;

const bare = (index: number, kind: S['AgentRunStep']['kind'], at: string, over: Partial<S['AgentRunStep']>): S['AgentRunStep'] => ({
  index,
  kind,
  role: null,
  text: null,
  name: null,
  arguments: null,
  result: null,
  changeSetId: null,
  atUtc: at,
  fullResultStored: false,
  ...over,
});

/** The feed rows of one complaint as steps: the customer's message, each tool call and what it got back, each proposal. */
function stepsOf(rows: FeedRow[]): S['AgentRunStep'][] {
  const steps: S['AgentRunStep'][] = [];
  const add = (kind: S['AgentRunStep']['kind'], at: string, over: Partial<S['AgentRunStep']>) => steps.push(bare(steps.length, kind, at, over));
  for (const f of rows) {
    const e = f.extra;
    const tool = typeof e.tool === 'string' ? e.tool : null;
    const args = typeof e.toolArgs === 'string' ? e.toolArgs : null;
    const result = typeof e.result === 'string' ? e.result : null;
    if (f.lane === 'customer') add('message', f.at, { role: 'user', text: f.text });
    else if (f.kind === 'reply') add('message', f.at, { role: 'assistant', text: f.text });
    else if (f.kind === 'read' && tool) {
      add('call', f.at, { name: tool, arguments: args });
      add('result', f.at, { name: tool, result });
    } else if (f.kind === 'proposing' && tool) add('call', f.at, { name: tool, arguments: args });
    else if (f.kind === 'refused') add('refused', f.at, { name: tool, text: f.text });
    else if (f.kind === 'proposed') {
      if (tool) add('result', f.at, { name: tool, result });
      add('proposed', f.at, { changeSetId: typeof e.changeSetId === 'string' ? e.changeSetId : null });
    } else add('notice', f.at, { text: f.text });
  }
  return steps;
}

function line(s: S['AgentRunStep']): string {
  if (s.kind === 'call') return `Called ${s.name}`;
  if (s.kind === 'result') return `${s.name} answered`;
  if (s.kind === 'proposed') return 'Proposed a change';
  return s.text ?? s.kind;
}

/** Every complaint the assistant took, newest started first. */
export function runs(st: MockStore): Run[] {
  const byComplaint = new Map<number, FeedRow[]>();
  for (const f of st.feed) {
    if (f.lane !== 'customer' && f.lane !== 'agent') continue;
    const id = f.extra.complaintId;
    if (typeof id !== 'number') continue;
    const rows = byComplaint.get(id) ?? [];
    rows.push(f);
    byComplaint.set(id, rows);
  }
  return [...byComplaint]
    .map(([complaintId, rows]) => {
      const steps = stepsOf(rows);
      return {
        id: runIdOf(st, complaintId),
        complaintId,
        startedAtUtc: rows[0]!.at,
        updatedAtUtc: rows[rows.length - 1]!.at,
        steps,
        proposed: steps.filter((s) => s.kind === 'proposed' && s.changeSetId).map((s) => s.changeSetId!),
      };
    })
    .reverse();
}

export const runOf = (st: MockStore, complaintId: number): Run | null => runs(st).find((r) => r.complaintId === complaintId) ?? null;

/** A person sees the runs that acted for them (all acted for Priya); an agent operator sees every run. */
export const seesRuns = (me: Person, viewAgentRuns: boolean): boolean => me === 'priya' || viewAgentRuns;

export function runSummary(r: Run): S['AgentRunSummary'] {
  const last = r.steps[r.steps.length - 1];
  return {
    id: r.id,
    agent: AGENT_ID,
    agentName: AGENT_NAME,
    actingFor: 'priya',
    actingForName: 'Priya Raman',
    kind: 'chat',
    startedAtUtc: r.startedAtUtc,
    updatedAtUtc: r.updatedAtUtc,
    steps: r.steps.length,
    lastStep: last ? line(last).slice(0, 200) : null,
    proposed: r.proposed,
  };
}

const ENTITIES = AGENT_MODEL.entities.map((e) => e.name);

/** GET /agents/{id}/view: the assistant's own view, acting for `forWhom`. */
export function agentSees(forWhom: Person): S['AgentSees'] {
  return {
    agent: AGENT_ID,
    agentName: AGENT_NAME,
    profile: 'declared',
    actingFor: forWhom,
    actingForName: nameOf(forWhom),
    modelHash: AGENT_MODEL.modelHash,
    ceiling: { actions: [REFUND_ACTION], entities: ENTITIES },
    tools: [...AGENT_MODEL.tools],
    entities: AGENT_MODEL.entities.map((e) => ({
      name: e.name,
      description: e.description,
      readOnly: e.readOnly,
      fields: e.fields.map((f) => ({ name: f.name, description: f.description, sensitive: f.sensitive, readOnly: f.readOnly })),
      links: [...e.links],
    })),
    canPropose: AGENT_MODEL.canPropose.map((a) => ({ action: a.action, label: a.label, approvals: a.approvals })),
    notVisible: AGENT_MODEL.notVisible.map((n) => ({
      name: n.name,
      kind: n.kind === 'values' ? 'field' : (n.kind as 'entity' | 'action'),
      reason: { code: n.kind === 'values' ? 'masked' : 'profile', params: {}, text: n.reason },
    })),
    raw: { describeModel: AGENT_MODEL.raw.describeModel, describeEntity: { ...AGENT_MODEL.raw.describeEntity } },
  };
}
