// Server JSON → the windows' shapes. Carried over from the sandbox (api/normalize): tolerant on purpose (camelCase or
// PascalCase, numbers as strings), and status words map to people's words; an unknown word is shown as it came, never
// replaced by a different word.
import type { FieldType, ServerText, StreamEvent } from './shapes.js';
import type { AgentWork, Author, Change, Decision, FieldChange, Page, Problem, RecordChange, StatusWord } from './types.js';

type Obj = Record<string, unknown>;

export function isObj(v: unknown): v is Obj {
  return typeof v === 'object' && v !== null && !Array.isArray(v);
}

/** Reads the first present key, trying camelCase and PascalCase of each name. */
export function get(o: unknown, ...names: string[]): unknown {
  if (!isObj(o)) return undefined;
  for (const n of names) {
    if (n in o) return o[n];
    const pascal = n.charAt(0).toUpperCase() + n.slice(1);
    if (pascal in o) return o[pascal];
  }
  return undefined;
}

export const str = (v: unknown, d = ''): string => (typeof v === 'string' ? v : typeof v === 'number' ? String(v) : d);
export const strOrNull = (v: unknown): string | null => (v == null || v === '' ? null : str(v));
export const num = (v: unknown, d = 0): number => {
  if (typeof v === 'number' && Number.isFinite(v)) return v;
  if (typeof v === 'string' && v.trim() !== '' && !Number.isNaN(Number(v))) return Number(v);
  return d;
};
export const arr = (v: unknown): unknown[] => (Array.isArray(v) ? v : []);
export const bool = (v: unknown): boolean => v === true || v === 'true';
/** A diff value: strings as they came, numbers and booleans as text, everything else as no value. */
const value = (v: unknown): string | null =>
  typeof v === 'string' ? v : typeof v === 'number' || typeof v === 'boolean' ? String(v) : null;

const STATUS_MAP: Readonly<Record<string, StatusWord>> = {
  proposed: 'proposed',
  pending: 'waiting',
  waiting: 'waiting',
  approved: 'approved',
  applied: 'applied',
  stale: 'stale',
  rejected: 'rejected',
  withdrawn: 'withdrawn',
  reverted: 'taken-back',
  takenback: 'taken-back',
  expired: 'expired',
  failed: 'failed',
};

/** "Pending" → "waiting", "Reverted" → "taken-back"; unknown words come through lowercased. */
export function normalizeStatus(v: unknown): StatusWord {
  const word = str(v).trim();
  return STATUS_MAP[word.toLowerCase().replace(/[\s_-]/g, '')] ?? word.toLowerCase();
}

/** "sam via agent:assistant" → {person: "sam", via: "assistant"}. */
export function normalizeAuthor(v: unknown): Author {
  const raw = str(v).trim();
  const m = /^(.*?)\s+via\s+(?:agent:)?(.+)$/i.exec(raw);
  return m ? { raw, person: m[1]!.trim(), via: m[2]!.trim(), viaId: `agent:${m[2]!.trim()}` } : { raw, person: raw, via: null, viaId: null };
}

/** A change's author by name: authorName and authorAgent from the server; the audit's "sam via agent:x" only if they are missing. */
function changeAuthor(v: unknown): Author {
  const parsed = normalizeAuthor(get(v, 'author'));
  const name = str(get(v, 'authorName')).trim();
  const agent = get(v, 'authorAgent');
  const agentId = get(v, 'authorAgentId');
  // authorAgent is the display name, shown as it is (ADR 0016 §18); an older server sent the id there.
  const shown = typeof agent === 'string' ? (/^agent:/i.test(agent) ? agent.replace(/^agent:/i, '') : agent).trim() || null : null;
  return {
    raw: parsed.raw,
    person: name || parsed.person,
    via: agent === undefined ? parsed.via : shown,
    viaId: typeof agentId === 'string' && agentId ? agentId : typeof agent === 'string' && /^agent:/i.test(agent) ? agent : null,
  };
}

export function normalizeServerText(v: unknown): ServerText | null {
  if (typeof v === 'string') return v === '' ? null : { code: '', text: v };
  if (!isObj(v)) return null;
  const params = get(v, 'params');
  return {
    code: str(get(v, 'code')),
    text: str(get(v, 'text')),
    ...(isObj(params)
      ? {
          params: Object.fromEntries(
            Object.entries(params).filter((e): e is [string, string | number] => typeof e[1] === 'string' || typeof e[1] === 'number'),
          ),
        }
      : {}),
  };
}

const FIELD_TYPES: readonly FieldType[] = ['money', 'number', 'date', 'datetime', 'boolean', 'text', 'masked'];

function field(v: unknown): FieldChange {
  const type = str(get(v, 'type')).toLowerCase() as FieldType;
  const f: FieldChange = {
    field: str(get(v, 'field')),
    before: value(get(v, 'before')),
    after: value(get(v, 'after')),
    ref: strOrNull(get(v, 'ref')),
    label: strOrNull(get(v, 'label')),
    type: FIELD_TYPES.includes(type) ? type : null,
    currency: strOrNull(get(v, 'currency')),
    technical: get(v, 'isTechnical') === true,
  };
  // E2 sends now on every field, null when the database agrees with before: only a value means the data moved.
  const now = value(get(v, 'now'));
  if (now !== null) f.now = now;
  return f;
}

const KINDS = { added: 'added', modified: 'modified', deleted: 'deleted' } as const;

function record(v: unknown): RecordChange {
  const kind = str(get(v, 'kind'), 'Modified').toLowerCase();
  return {
    entity: str(get(v, 'entity')),
    entityLabel: str(get(v, 'entityLabel')).trim() || null,
    displayName: strOrNull(get(v, 'displayName')),
    key: str(get(v, 'key')),
    kind: KINDS[kind as keyof typeof KINDS] ?? 'modified',
    fields: arr(get(v, 'fields')).map(field),
    notice: str(get(v, 'notice')).trim() || null,
    payload: typeof get(v, 'payload') === 'string' ? (get(v, 'payload') as string) : null,
    stampedOnly: get(v, 'stampedOnly') === true,
    technical: get(v, 'isTechnical') === true,
  };
}

function decision(v: unknown): Decision {
  const id = str(get(v, 'approverId', 'by'));
  return {
    by: str(get(v, 'approverName')) || id,
    byId: id,
    decision: /^reject/i.test(str(get(v, 'decision'))) ? 'reject' : 'approve',
    at: str(get(v, 'atUtc', 'at')),
    reason: strOrNull(get(v, 'reason')),
    askedQuestions: num(get(v, 'askedQuestions')),
    selfApprovalInDevelopment: bool(get(v, 'selfApprovalInDevelopment')),
  };
}

function normalizeAgentWork(v: unknown): AgentWork | null {
  if (!isObj(v)) return null;
  const steps = get(v, 'steps');
  return {
    startedBy: str(get(v, 'startedBy'), 'chat'),
    startedAt: strOrNull(get(v, 'startedAtUtc')),
    steps: steps == null ? null : num(steps),
    tools: arr(get(v, 'tools')).map((x) => str(x)).filter(Boolean),
    entitiesRead: arr(get(v, 'entitiesRead')).map((x) => str(x)).filter(Boolean),
    refused: bool(get(v, 'refused')),
  };
}

/** A change from the server; `detail` says whether this is its own answer or an item of a list (lists read fewer things). */
export function normalizeChange(v: unknown, detail: Change['detail'] = 'list'): Change {
  const status = normalizeStatus(get(v, 'status'));
  const records = arr(get(v, 'changes')).map(record);
  const nowSent = records.some((r) => r.fields.some((f) => f.now !== undefined));
  return {
    id: str(get(v, 'id')),
    version: num(get(v, 'version')),
    detail: detail === 'own' ? 'own' : 'list',
    action: str(get(v, 'action')),
    actionLabel: strOrNull(get(v, 'actionLabel')),
    title: strOrNull(get(v, 'title')),
    summary: strOrNull(get(v, 'summary')),
    status,
    serverStatus: str(get(v, 'status')),
    author: changeAuthor(v),
    initiator: str(get(v, 'initiator'), 'Human'),
    requiredApprovals: num(get(v, 'requiredApprovals'), 1),
    approvals: num(get(v, 'approvals')),
    decisions: arr(get(v, 'decisions')).map(decision),
    reason: strOrNull(get(v, 'reason')),
    records,
    hasHiddenChanges: bool(get(v, 'hasChangesYouCannotSee')),
    effects: arr(get(v, 'effects')).map((e) => ({ kind: str(get(e, 'kind')), text: str(get(e, 'text')) })),
    revertOf: strOrNull(get(v, 'revertOf')),
    createdAt: str(get(v, 'createdAtUtc')),
    expiresAt: str(get(v, 'expiresAtUtc')),
    can: {
      approve: bool(get(v, 'canApprove')),
      withdraw: bool(get(v, 'canWithdraw')),
      apply: bool(get(v, 'canApply')),
      revert: bool(get(v, 'canRevert')),
    },
    // The server says it when it knows; without its word, a "now" value on a field is the sign.
    outOfDate: status === 'waiting' && (typeof get(v, 'outOfDate') === 'boolean' ? get(v, 'outOfDate') === true : nowSent),
    deliveryNote: str(get(v, 'deliveryNote')).trim() || null,
    whyYou: normalizeServerText(get(v, 'whyYou')),
    canTakeBack: bool(get(v, 'canTakeBack')),
    noTakeBack: normalizeServerText(get(v, 'noTakeBack')),
    instructions: arr(get(v, 'instructions')).filter(isObj).map((i) => ({ source: str(get(i, 'source')), id: str(get(i, 'id')), version: typeof get(i, 'version') === 'number' ? (get(i, 'version') as number) : 0 })),
    isTrial: bool(get(v, 'isTrial')),
    trialNote: normalizeServerText(get(v, 'trialNote')),
    statusReason: normalizeServerText(get(v, 'statusReason')),
    runId: strOrNull(get(v, 'runId')),
    agentWork: normalizeAgentWork(get(v, 'agentWork')),
    samePending: arr(get(v, 'samePending'))
      .map((t) => ({ id: str(get(t, 'id')), createdAt: str(get(t, 'createdAtUtc')) }))
      .filter((t) => t.id !== ''),
    samePendingText: normalizeServerText(get(v, 'samePendingText')),
    // ADR 0022: the approvers by name when the server's list says (null: the window counts instead); an older server
    // without the fields reads as null and false.
    approverNames: Array.isArray(get(v, 'approverNames')) ? arr(get(v, 'approverNames')).map((x) => str(x)).filter(Boolean) : null,
    appliesOnApprove: get(v, 'appliesOnApprove') === true,
    canAsk: bool(get(v, 'canAsk')),
    questionCount: num(get(v, 'questionCount')),
  };
}

export function normalizePage<T>(v: unknown, item: (x: unknown) => T): Page<T> {
  return { items: arr(get(v, 'items')).map(item), next: strOrNull(get(v, 'next')) };
}

export function normalizeProblem(status: number, body: unknown): Problem {
  const p: Problem = {
    status,
    title: str(get(body, 'title'), `HTTP ${status}`),
    detail: strOrNull(get(body, 'detail')),
    code: strOrNull(get(body, 'code')),
    traceId: strOrNull(get(body, 'traceId')),
  };
  const current = get(body, 'current');
  if (current !== undefined && current !== null) p.current = current;
  return p;
}

/** One message of /vetoable/events → an event, or null for messages the client does not act on (unknown names). */
export function parseStreamEvent(name: string, id: string, data: string): StreamEvent | null {
  const json = (): unknown => (data === '' ? null : JSON.parse(data));
  switch (name) {
    case 'ready':
      return { kind: 'ready', seq: num(id, 0) };
    case 'changeset': {
      const j = json();
      const changeSetId = str(get(j, 'changeSetId'));
      if (!changeSetId) return null;
      return { kind: 'change', seq: num(id, 0), type: str(get(j, 'type')), changeSetId, version: num(get(j, 'version')) };
    }
    case 'question': {
      const j = json();
      const changeSetId = str(get(j, 'changeSetId'));
      return changeSetId ? { kind: 'question', seq: num(id, 0), changeSetId } : null;
    }
    case 'run': {
      const runId = str(get(json(), 'runId'));
      return runId ? { kind: 'run', runId } : null;
    }
    case 'resync':
      return { kind: 'resync', reason: str(get(json(), 'reason'), 'too-far-behind') };
    case 'evicted':
      return { kind: 'evicted' };
    default:
      return null;
  }
}
