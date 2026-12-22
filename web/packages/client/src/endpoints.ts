// The endpoints of openapi/vetoable.json, one entry per operationId. The `satisfies` below makes the compiler check that
// every operation of the spec has an entry here and that nothing else does: regenerate the types (npm run gen) after the
// spec changes and the build says what to add.
import type { operations } from './generated/openapi.js';

export type HttpMethod = 'GET' | 'POST';

export interface EndpointDef {
  readonly method: HttpMethod;
  /** Relative to the client's base URL (default "/vetoable"); "{name}" is a path parameter. */
  readonly path: string;
  /** The write must be sent with X-Vetoable-Request (ADR 0015 §4). */
  readonly csrf?: boolean;
  /** The write takes If-Match: "v{version}" (ADR 0015 §5) and may answer 412. */
  readonly ifMatch?: boolean;
}

export const endpoints = {
  listChangeSets: { method: 'GET', path: '/changesets' },
  proposeChangeSet: { method: 'POST', path: '/changesets', csrf: true },
  getChangeSet: { method: 'GET', path: '/changesets/{id}' },
  approveChangeSet: { method: 'POST', path: '/changesets/{id}/approve', csrf: true, ifMatch: true },
  rejectChangeSet: { method: 'POST', path: '/changesets/{id}/reject', csrf: true, ifMatch: true },
  withdrawChangeSet: { method: 'POST', path: '/changesets/{id}/withdraw', csrf: true, ifMatch: true },
  applyChangeSet: { method: 'POST', path: '/changesets/{id}/apply', csrf: true, ifMatch: true },
  revertChangeSet: { method: 'POST', path: '/changesets/{id}/revert', csrf: true, ifMatch: true },
  /** Questions about a suggestion (ADR 0023): the thread, and asking (synchronous; the same id again is the same turn). */
  listQuestions: { method: 'GET', path: '/changesets/{id}/questions' },
  askQuestion: { method: 'POST', path: '/changesets/{id}/questions', csrf: true },
  /** Who I am and what this server maps for me. */
  getMeta: { method: 'GET', path: '/meta' },
  /** One SSE stream per page (design §7). */
  events: { method: 'GET', path: '/events' },
  /** The record badge and history: the key goes in the query (?key=), escaped by recordKey(). */
  getRecordSummary: { method: 'GET', path: '/records/{entity}/summary' },
  getRecordHistory: { method: 'GET', path: '/records/{entity}/history' },
  listAudit: { method: 'GET', path: '/audit' },
  verifyAudit: { method: 'GET', path: '/audit/verify' },
  exportAudit: { method: 'GET', path: '/audit/export' },
  listAgentRuns: { method: 'GET', path: '/agents/runs' },
  getAgentRun: { method: 'GET', path: '/agents/runs/{id}' },
  /** How the assistant is doing (ADR 0024 step 1): counts per agent and action, and the reasons people gave. */
  getReviewRecord: { method: 'GET', path: '/review-record' },
  /** Every setting in force, grouped for people (ADR 0030 step 1): read-only. */
  getSettings: { method: 'GET', path: '/settings' },
  listAgents: { method: 'GET', path: '/agents' },
  getAgentView: { method: 'GET', path: '/agents/{id}/view' },
  /** The staff chat (design §19). */
  startConversation: { method: 'POST', path: '/agents/chat/conversations', csrf: true },
  /** My conversations, newest first (ADR 0016 §22): <vetoable-assistant> and the console's Assistant tab. */
  listConversations: { method: 'GET', path: '/agents/chat/conversations' },
  sendMessage: { method: 'POST', path: '/agents/chat/conversations/{id}/messages', csrf: true },
  listMessages: { method: 'GET', path: '/agents/chat/conversations/{id}/messages' },
} as const satisfies { readonly [K in keyof operations]: EndpointDef };

export type OperationId = keyof typeof endpoints;

/** The library's CSRF header: sent on every write, whatever the sign-in (a cross-site form cannot set it). */
export const CSRF_HEADER = 'X-Vetoable-Request';
export const CSRF_VALUE = '1';

/** The ETag of a change and the If-Match of a decision: "v{version}". */
export const ifMatch = (version: number): string => `"v${version}"`;

/** "v12" (with or without quotes, weak or not) → 12; anything else → null. */
export function versionOfETag(etag: string | null | undefined): number | null {
  const m = /^(?:W\/)?"?v(\d+)"?$/.exec((etag ?? '').trim());
  return m ? Number(m[1]) : null;
}

export const DEFAULT_BASE_URL = '/vetoable';

/** "/changesets/{id}/approve" + {id} → "/changesets/<id>/approve" (each value URL-encoded). */
export function fillPath(path: string, params: Readonly<Record<string, string>> = {}): string {
  return path.replace(/\{(\w+)\}/g, (_, name: string) => {
    const v = params[name];
    if (v === undefined) throw new Error(`Missing path parameter "${name}" for ${path}`);
    return encodeURIComponent(v);
  });
}
