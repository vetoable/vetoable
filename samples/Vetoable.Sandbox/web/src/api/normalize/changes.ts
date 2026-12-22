// Changes: status words, people, records, the change card and what the agent sees of it.
import type { AgentChangeSetView, ChangeSet, ChangeStatus, Decision, PersonId, RecordChange } from '../types';
import { get, str, strOrNull, num, numOrNull, arr, bool, rawText } from './json';

export const STATUS_MAP: Record<string, ChangeStatus> = {
  proposed: 'proposed',
  waiting: 'waiting',
  pending: 'waiting',
  approved: 'approved',
  applied: 'applied',
  merged: 'applied',
  stale: 'stale',
  rejected: 'rejected',
  withdrawn: 'withdrawn',
  takenback: 'taken-back',
  reverted: 'taken-back',
  expired: 'expired',
  failed: 'failed',
};

export function normalizeStatus(v: unknown): ChangeStatus {
  const word = str(v).trim();
  return STATUS_MAP[word.toLowerCase().replace(/[\s_-]/g, '')] ?? word.toLowerCase();
}

export const PEOPLE: PersonId[] = ['priya', 'nora', 'marcus'];
export function normalizePerson(v: unknown): PersonId | string {
  const s = str(v).toLowerCase();
  return PEOPLE.find((p) => s === p || s.startsWith(p + ' ')) ?? s;
}
export const asPerson = (v: unknown): PersonId => {
  const p = normalizePerson(v);
  return (PEOPLE as string[]).includes(p) ? (p as PersonId) : 'priya';
};
export const cap = (s: string) => s.charAt(0).toUpperCase() + s.slice(1);

export function decision(v: unknown): Decision {
  const by = normalizePerson(get(v, 'by', 'approverId'));
  return { by, name: str(get(v, 'name'), cap(by)), at: str(get(v, 'at', 'atUtc')), reason: strOrNull(get(v, 'reason')) };
}

export function record(v: unknown): RecordChange {
  const key = strOrNull(get(v, 'key'));
  const isNew = bool(get(v, 'isNew')) || key == null;
  const entity = str(get(v, 'entity'));
  return {
    entity,
    key,
    isNew,
    label: str(get(v, 'label'), isNew ? `${entity} (new)` : `${entity} ${key ?? ''}`.trim()),
    fields: arr(get(v, 'fields')).map((f) => {
      const kind = str(get(f, 'kind'), 'text');
      const before = get(f, 'before');
      const after = get(f, 'after');
      return {
        field: str(get(f, 'field')),
        label: str(get(f, 'label', 'field')),
        kind: (['money', 'text', 'status', 'masked'].includes(kind) ? kind : 'text') as RecordChange['fields'][number]['kind'],
        before: typeof before === 'number' || typeof before === 'string' ? before : null,
        after: typeof after === 'number' || typeof after === 'string' ? after : null,
        ...(typeof get(f, 'now') === 'number' || typeof get(f, 'now') === 'string' ? { now: get(f, 'now') as string | number } : {}),
      };
    }),
  };
}

export function normalizeChangeSet(v: unknown): ChangeSet {
  const author = get(v, 'author');
  const viaAssistant = bool(get(author, 'viaAssistant'));
  const rejectedBy = get(v, 'rejectedBy');
  return {
    id: str(get(v, 'id')),
    title: str(get(v, 'title')),
    status: normalizeStatus(get(v, 'status')),
    required: num(get(v, 'required', 'requiredApprovals'), 1),
    approvals: arr(get(v, 'approvals')).map(decision),
    approvers: arr(get(v, 'approvers')).map((a) => {
      const id = asPerson(get(a, 'id'));
      return { id, name: str(get(a, 'name'), cap(id)), role: str(get(a, 'role')) };
    }),
    author: {
      id: asPerson(get(author, 'id')),
      // The server says "Northwind Assistant for Priya Raman"; the card says the assistant part itself.
      name: str(get(author, 'name')).replace(/^Northwind Assistant for /, '') || cap(asPerson(get(author, 'id'))),
      viaAssistant,
    },
    proposedAt: str(get(v, 'proposedAt')),
    orderId: numOrNull(get(v, 'orderId')),
    records: arr(get(v, 'records')).map(record),
    effects: arr(get(v, 'effects')).map((e) => ({
      kind: 'email' as const,
      to: str(get(e, 'to')),
      name: str(get(e, 'name'), str(get(e, 'to')).replace(/\s*<.*>$/, '')),
      subject: str(get(e, 'subject')),
      preview: str(get(e, 'preview', 'body')),
    })),
    reason: strOrNull(get(v, 'reason')),
    rejectedBy: rejectedBy == null ? null : decision(rejectedBy),
    takesBack: strOrNull(get(v, 'takesBack')),
    takenBackBy: strOrNull(get(v, 'takenBackBy')),
    action: str(get(v, 'action')),
    libraryStatus: str(get(v, 'libraryStatus')),
    whyYou: str(get(v, 'whyYou')),
    people: arr(get(v, 'people')).map((p) => ({
      id: asPerson(get(p, 'id')),
      canApprove: bool(get(p, 'canApprove')),
      canWithdraw: bool(get(p, 'canWithdraw')),
      canRevert: bool(get(p, 'canRevert')),
    })),
    version: num(get(v, 'version')),
    event: strOrNull(get(v, 'event')),
    item: strOrNull(get(v, 'item')),
    outOfDate: bool(get(v, 'outOfDate')),
    noTakeBack: strOrNull(get(v, 'noTakeBack')),
  };
}


export function normalizeAgentView(v: unknown): AgentChangeSetView {
  return {
    id: str(get(v, 'id')),
    title: str(get(v, 'title')),
    status: normalizeStatus(get(v, 'status')),
    records: arr(get(v, 'records')).map(record),
    effects: arr(get(v, 'effects')).map((e) => str(e)),
    note: strOrNull(get(v, 'note')),
    raw: rawText(get(v, 'raw')),
  };
}
