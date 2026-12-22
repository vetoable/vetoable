// The audit log's reads (E2): the query, and the answer of a verify. Split from shapes-windows.ts, which re-exports them.

export interface AuditQuery {
  changeSet?: string;
  /** "Entity:key" (auditors only). */
  record?: string;
  /** A person's id: their own acts and what an agent did for them (auditors only). */
  actor?: string;
  /** ISO date-time, inclusive. */
  from?: string;
  /** ISO date-time, exclusive. */
  to?: string;
  cursor?: string | null;
  /** 1-500, default 100. */
  limit?: number;
}

export interface AuditProblem {
  code: 'entry-changed' | 'entries-missing' | 'entry-without-change' | 'unknown-version' | 'version-went-back' | 'unknown-event' | 'suggestion-changed' | (string & { readonly __code?: never });
  changeSetId: string;
  seq: number | null;
  text: string;
  /** With suggestion-changed: the part of the stored suggestion that is not what its entries recorded ("diff", "status", "approvals", ...); else null (ADR 0029). */
  element: string | null;
}

export interface AuditVerifyResult {
  intact: boolean;
  checked: number;
  firstBroken: number | null;
  problems: AuditProblem[];
  /** Per entry, for one change; empty for the whole log. */
  entries: { seq: number; state: 'ok' | 'broken' | 'unchecked' }[];
}
