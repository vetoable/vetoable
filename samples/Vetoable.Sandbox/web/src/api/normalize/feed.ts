// The feed, the history, the state snapshot and the assistant's run.
import type { AgentRun, FeedItem, HistoryEntry, SandboxState } from '../types';
import { normalizeChangeSet } from './changes';
import { normalizeOrder } from './shop';
import { isObj, get, str, strOrNull, num, numOrNull, arr, bool } from './json';

const STEPS = ['said', 'read', 'decided', 'proposing', 'refused', 'proposed', 'reply', 'stopped'];

export function normalizeFeedItem(v: unknown): FeedItem {
  const kind = str(get(v, 'kind'));
  const id = str(get(v, 'id'));
  const at = str(get(v, 'at'));
  if (kind === 'complaint') {
    return {
      kind,
      id,
      at,
      complaintId: str(get(v, 'complaintId')),
      orderId: num(get(v, 'orderId')),
      amount: num(get(v, 'amount')),
      text: str(get(v, 'text')),
    };
  }
  if (kind === 'email') {
    return {
      kind,
      id,
      at,
      to: str(get(v, 'to')),
      name: str(get(v, 'name')),
      subject: str(get(v, 'subject')),
      body: str(get(v, 'body')),
      changesetId: strOrNull(get(v, 'changesetId')),
      orderId: numOrNull(get(v, 'orderId')),
    };
  }
  const tool = get(v, 'tool');
  const refusal = get(v, 'refusal');
  const outcome = str(get(v, 'outcome'), 'ok');
  const lane = str(get(v, 'lane'), 'agent');
  const step = str(get(v, 'step'), 'said');
  const laneComplaint = lane.startsWith('customer-chat:') ? lane.slice('customer-chat:'.length) : null;
  const resultText = get(v, 'resultText');
  return {
    kind: 'agentStep',
    id,
    at,
    complaintId: strOrNull(get(v, 'complaintId')) ?? laneComplaint,
    orderId: numOrNull(get(v, 'orderId')),
    lane,
    step: (STEPS.includes(step) ? step : 'said') as 'said',
    text: str(get(v, 'text')),
    tool: isObj(tool) ? { name: str(get(tool, 'name')), args: get(tool, 'args') ?? null } : null,
    result: get(v, 'result') ?? null,
    resultText: typeof resultText === 'string' ? resultText : resultText == null ? null : JSON.stringify(resultText),
    outcome: (['ok', 'fooled', 'refused', 'answer'].includes(outcome) ? outcome : 'ok') as 'ok',
    refusal: isObj(refusal) ? { title: str(get(refusal, 'title')), detail: str(get(refusal, 'detail')) } : null,
    changesetId: strOrNull(get(v, 'changesetId')),
    expand: bool(get(v, 'expand')),
    scripted: bool(get(v, 'scripted')),
  };
}

/** Who did it, from the line itself (the server does not send it). */
export function historyActor(kind: string, text: string): HistoryEntry['actor'] {
  if (kind === 'email') return 'system';
  if (/^Northwind Assistant\b/.test(text)) return 'assistant';
  if (kind === 'shop' && /^Customer complained\b/.test(text)) return 'customer';
  return 'person';
}

export function normalizeHistory(v: unknown): HistoryEntry {
  const audit = get(v, 'audit');
  const kind = str(get(v, 'kind'), 'change');
  const text = str(get(v, 'text'));
  const k = (['shop', 'change', 'email'].includes(kind) ? kind : 'change') as HistoryEntry['kind'];
  return {
    id: str(get(v, 'id')),
    at: str(get(v, 'at')),
    kind: k,
    actor: (str(get(v, 'actor')) as HistoryEntry['actor']) || historyActor(k, text),
    text,
    orderId: numOrNull(get(v, 'orderId')),
    changesetId: strOrNull(get(v, 'changesetId')),
    change: strOrNull(get(v, 'change')),
    audit: isObj(audit) ? { seq: num(get(audit, 'seq')), hash: str(get(audit, 'hash')), prev: strOrNull(get(audit, 'prev')) } : null,
    raw: get(v, 'raw') ?? null,
    tampered: bool(get(v, 'tampered')),
  };
}

export function normalizeState(v: unknown): SandboxState {
  return {
    cellId: str(get(v, 'cellId')),
    orders: arr(get(v, 'orders')).map(normalizeOrder),
    changesets: arr(get(v, 'changesets')).map(normalizeChangeSet),
    feed: arr(get(v, 'feed')).map(normalizeFeedItem),
    history: arr(get(v, 'history')).map(normalizeHistory),
    lastEventId: num(get(v, 'lastEventId')),
  };
}


export function normalizeAgentRun(v: unknown): AgentRun {
  return {
    complaintId: str(get(v, 'complaintId')),
    orderId: numOrNull(get(v, 'orderId')),
    agent: str(get(v, 'agent'), 'Northwind Assistant'),
    actingFor: str(get(v, 'actingFor'), 'Priya Raman'),
    scriptedModel: bool(get(v, 'scriptedModel')),
    steps: arr(get(v, 'steps'))
      .map(normalizeFeedItem)
      .filter((s): s is AgentRun['steps'][number] => s.kind === 'agentStep'),
  };
}
