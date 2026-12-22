// The plumbing of the library mock (mock/library.ts): who is asking, answers in the server's wire shapes, problem details
// with the library's codes, and pages with an opaque cursor.
import { ApiError } from '../../client';
import { PEOPLE } from '../data';
import type { MockStore } from '../store';

export type Person = 'priya' | 'nora' | 'marcus';

/** One request, as a route sees it. */
export interface Req {
  st: MockStore;
  me: Person;
  method: string;
  /** Relative to /vetoable, decoded segments not yet split ("/changesets/<id>/approve"). */
  path: string;
  query: URLSearchParams;
  headers: Headers;
  body: unknown;
  signal: AbortSignal | null;
}

/** The library's roles in the shop: Nora and Marcus are auditors, Priya is the agent's subject; nobody administers, sees how the assistant is doing or views the settings (the sandbox has no admin role). */
export const RIGHTS: Record<Person, { readAudit: boolean; viewAgentRuns: boolean; administer: boolean; viewReviewRecord: boolean; viewSettings: boolean }> = {
  priya: { readAudit: false, viewAgentRuns: true, administer: false, viewReviewRecord: false, viewSettings: false },
  nora: { readAudit: true, viewAgentRuns: false, administer: false, viewReviewRecord: false, viewSettings: false },
  marcus: { readAudit: true, viewAgentRuns: false, administer: false, viewReviewRecord: false, viewSettings: false },
};

export const nameOf = (p: Person): string => PEOPLE.find((x) => x.id === p)?.name ?? p;
export const mayApprove = (p: Person): boolean => PEOPLE.some((x) => x.id === p && x.mayApprove);

let traces = 0;

/** A problem as the real server writes it (VetoableProblem); 412 carries the change as it is now. */
export function problemBody(e: ApiError, current?: unknown): Record<string, unknown> {
  const p = e.problem;
  return {
    type: 'about:blank',
    title: p.title,
    status: p.status,
    detail: p.detail ?? p.title,
    code: p.code ?? 'bad-request',
    traceId: `mock-${(++traces).toString(16).padStart(8, '0')}`,
    ...(current !== undefined ? { current } : {}),
  };
}

export function answer(body: unknown, status = 200, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json', ...headers },
  });
}

export function fail(e: ApiError, current?: unknown): Response {
  return answer(problemBody(e, current), e.status);
}

/** The ETag of a change, and what If-Match carries. */
export const etag = (version: number): string => `"v${version}"`;

/** If-Match: "v12" → 12, "*" or none → null (unconditional, ADR 0015 §5); anything else is 400. */
export function readIfMatch(r: Req): number | null {
  const h = r.headers.get('If-Match');
  if (h == null || h.trim() === '*') return null;
  const m = /^(?:W\/)?"v(\d+)"$/.exec(h.trim());
  if (!m) throw r.st.problem(400, 'If-Match is "v{version}" as the change was shown, or *.');
  return Number(m[1]);
}

/** ADR 0015 §4: a write not signed in with a Bearer token must carry X-Vetoable-Request. */
export function csrf(r: Req): void {
  const bearer = /^Bearer\s/i.test(r.headers.get('Authorization') ?? '');
  if (!bearer && !r.headers.has('X-Vetoable-Request'))
    throw r.st.problem(403, 'Send the header X-Vetoable-Request: 1 with every write that is not authenticated by a Bearer token.', 'csrf-header-missing');
}

/** A page of items by an opaque cursor ("o<offset>"); limit 1..max, default def. */
export function page<T>(r: Req, items: readonly T[], def = 50, max = 100): { items: T[]; next: string | null } {
  const rawLimit = r.query.get('limit');
  const limit = rawLimit == null || rawLimit === '' ? def : Number(rawLimit);
  if (!Number.isInteger(limit) || limit < 1 || limit > max) throw r.st.problem(400, `limit is 1 to ${max}.`);
  const cursor = r.query.get('cursor');
  let from = 0;
  if (cursor) {
    const m = /^o(\d+)$/.exec(cursor);
    if (!m) throw r.st.problem(400, 'This cursor is not one this server gave.');
    from = Number(m[1]);
  }
  const slice = items.slice(from, from + limit);
  return { items: slice, next: from + limit < items.length ? `o${from + limit}` : null };
}

export function required(r: Req, name: string): string {
  const v = r.query.get(name);
  if (v == null || v === '') throw r.st.problem(400, `${name} is required.`);
  return v;
}
