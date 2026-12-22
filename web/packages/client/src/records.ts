// Reads for the record and audit windows.
// The record key goes in the query, escaped as changes show it (recordKey()); changes in answers go through the cache.
import type { Core } from './core.js';
import { arr, bool, get, normalizeChange, normalizePage, num, str, strOrNull } from './normalize.js';
import { type AuditEntry, type AuditQuery, type AuditVerifyResult, type RecordSummary } from './shapes.js';
import { endpoints } from './endpoints.js';
import type { Change, Page } from './types.js';

export interface RecordHistoryItem {
  change: Change;
  /** The change's audit entries, oldest first. */
  audit: AuditEntry[];
}

export function normalizeAuditEntry(v: unknown): AuditEntry {
  return {
    seq: num(get(v, 'seq')),
    changeSetId: str(get(v, 'changeSetId')),
    event: str(get(v, 'event')),
    actor: str(get(v, 'actor')),
    actorName: str(get(v, 'actorName')) || str(get(v, 'actor')),
    actorAgent: strOrNull(get(v, 'actorAgent')),
    sentence: strOrNull(get(v, 'sentence')),
    package: strOrNull(get(v, 'package')),
    at: str(get(v, 'atUtc', 'at')),
    payloadJson: str(get(v, 'payloadJson')),
    prevHash: str(get(v, 'prevHash')),
    hash: str(get(v, 'hash')),
    hashVersion: get(v, 'hashVersion') == null ? 1 : num(get(v, 'hashVersion')),
    masked: bool(get(v, 'masked')),
  };
}

export function normalizeVerify(v: unknown): AuditVerifyResult {
  return {
    intact: bool(get(v, 'intact')),
    checked: num(get(v, 'checked')),
    firstBroken: get(v, 'firstBroken') == null ? null : num(get(v, 'firstBroken')),
    problems: arr(get(v, 'problems')).map((p) => ({
      code: str(get(p, 'code')),
      changeSetId: str(get(p, 'changeSetId')),
      seq: get(p, 'seq') == null ? null : num(get(p, 'seq')),
      text: str(get(p, 'text')),
      element: strOrNull(get(p, 'element')),
    })),
    entries: arr(get(v, 'entries')).map((e) => {
      const state = str(get(e, 'state'));
      return { seq: num(get(e, 'seq')), state: state === 'broken' || state === 'unchecked' ? state : 'ok' };
    }),
  };
}

export async function recordSummary(core: Core, entity: string, key: string): Promise<RecordSummary> {
  const { body } = await core.transport.send(endpoints.getRecordSummary, { params: { entity }, query: { key } });
  return {
    entity: str(get(body, 'entity'), entity),
    key: str(get(body, 'key'), key),
    waiting: num(get(body, 'waiting')),
    approved: num(get(body, 'approved')),
    capped: bool(get(body, 'capped')),
    lastChangeId: strOrNull(get(body, 'lastChangeId')),
    lastChangedAt: strOrNull(get(body, 'lastChangedAtUtc')),
  };
}

export async function recordHistory(
  core: Core,
  entity: string,
  key: string,
  page: { cursor?: string | null; limit?: number } = {},
): Promise<Page<RecordHistoryItem>> {
  const { body } = await core.transport.send(endpoints.getRecordHistory, {
    params: { entity },
    query: { key, cursor: page.cursor ?? undefined, limit: page.limit },
  });
  return normalizePage(body, (x) => ({
    change: core.cache.put(normalizeChange(get(x, 'change'))),
    audit: arr(get(x, 'audit')).map(normalizeAuditEntry),
  }));
}

export async function listAudit(core: Core, q: AuditQuery = {}): Promise<Page<AuditEntry>> {
  const { body } = await core.transport.send(endpoints.listAudit, {
    query: { changeSet: q.changeSet, record: q.record, actor: q.actor, from: q.from, to: q.to, cursor: q.cursor ?? undefined, limit: q.limit },
  });
  return normalizePage(body, normalizeAuditEntry);
}

/** One change's chain (anyone who may see it), or the whole log (auditors). */
export async function verifyAudit(core: Core, changeSet?: string): Promise<AuditVerifyResult> {
  const { body } = await core.transport.send(endpoints.verifyAudit, { query: { changeSet } });
  return normalizeVerify(body);
}
