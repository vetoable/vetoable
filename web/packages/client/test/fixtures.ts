// Answers in the server's wire shape. The contract test checks every fixture against openapi/vetoable.json, so a component
// test cannot pass on a shape the server does not send (review 08.12 §3.5: the sandbox mock had drifted).
import type { PersonChangeSetWire } from '../src/types.js';

export const ID = '3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11';
export const ID2 = '9a7e1d2c-3b4f-4a5e-8d6c-1f2e3a4b5c66';

export type WireChange = PersonChangeSetWire;
type WireField = WireChange['changes'][number]['fields'][number];
type WireEffect = WireChange['effects'][number];

/** A field as a test writes it: the server's per-field words default to the field's name, plain text, no "now". */
export type LooseField = Pick<WireField, 'field' | 'before' | 'after'> & Partial<WireField>;
/** A change as a test writes it: fields may leave out what the server fills for people. */
export type LooseChange = Omit<WireChange, 'changes'> & {
  changes: { entity: string; entityLabel?: string; notice?: string | null; payload?: string | null; stampedOnly?: boolean; isTechnical?: boolean; key: string; kind: WireChange['changes'][number]['kind']; fields: LooseField[] }[];
};
export type { WireEffect };

export const wireField = (f: LooseField): WireField => ({ ref: null, label: f.field, type: 'text', currency: null, now: null, isTechnical: false, ...f });

/** A full PersonChangeSet as the server sends it (every required field), from a test's looser version. */
export function wireChange(over: Partial<LooseChange> = {}): WireChange {
  const c: LooseChange = {
    id: ID,
    action: 'refunds.issue',
    actionLabel: 'Refund',
    title: 'Refund $49.90 · Order 10249',
    summary: null,
    status: 'Pending',
    author: 'sam via agent:assistant',
    authorName: 'Sam',
    authorAgent: 'Northwind Assistant',
    authorAgentId: 'agent:assistant',
    initiator: 'Agent',
    requiredApprovals: 1,
    approvals: 0,
    decisions: [],
    reason: null,
    approverNames: null,
    canAsk: false,
    questionCount: 0,
    appliesOnApprove: false,
    changes: [
      {
        entity: 'Order',
        key: '10249',
        kind: 'Modified',
        fields: [
          { field: 'Refunded', before: '0.00', after: '49.90' },
          { field: 'Status', before: 'Shipped', after: 'Partly refunded' },
        ],
      },
      { entity: 'Refund', key: '+1', kind: 'Added', fields: [{ field: 'Amount', before: null, after: '49.90' }] },
    ],
    hasChangesYouCannotSee: false,
    effects: [{ kind: 'email', text: 'Email to Laurence Lebihan: your refund of $49.90 is on its way' }],
    revertOf: null,
    createdAtUtc: '2026-12-09T10:00:00Z',
    expiresAtUtc: '2026-12-16T10:00:00Z',
    canApprove: true,
    canWithdraw: false,
    canApply: false,
    canRevert: false,
    version: 1,
    whyYou: { code: 'policy', params: { required: '1' }, text: 'Why you: one approval is needed, and yours counts.' },
    outOfDate: false,
    runId: null,
    agentWork: null,
    canTakeBack: false,
    noTakeBack: null,
    instructions: [],
    isTrial: false,
    trialNote: null,
    statusReason: null,
    samePending: [],
    samePendingText: null,
    deliveryNote: null,
    ...over,
  };
  return {
    ...c,
    changes: c.changes.map((r) => ({ ...r, entityLabel: r.entityLabel ?? r.entity, notice: r.notice ?? null, payload: r.payload ?? null, stampedOnly: r.stampedOnly ?? false, isTechnical: r.isTechnical ?? false, fields: r.fields.map(wireField) })),
  };
}

export function json(body: unknown, init: { status?: number; headers?: Record<string, string> } = {}): Response {
  const status = init.status ?? 200;
  return new Response(body === undefined ? null : JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json', ...init.headers },
  });
}

export function problem(status: number, code: string, extra: Record<string, unknown> = {}): Response {
  return json({ title: 'Problem', status, detail: `detail of ${code}`, code, traceId: '00-abc-01', ...extra }, { status });
}

export interface Recorded {
  method: string;
  url: URL;
  headers: Headers;
  body: unknown;
}

/** A fetch that records each request and answers with the handler. */
export function fakeFetch(handler: (req: Recorded) => Response | Promise<Response>) {
  const calls: Recorded[] = [];
  const fn = async (input: RequestInfo | URL, init: RequestInit = {}): Promise<Response> => {
    const req: Recorded = {
      method: (init.method ?? 'GET').toUpperCase(),
      url: new URL(String(input), 'http://127.0.0.1'),
      headers: new Headers(init.headers),
      body: typeof init.body === 'string' ? JSON.parse(init.body) : undefined,
    };
    calls.push(req);
    return handler(req);
  };
  return Object.assign(fn as typeof fetch, { calls });
}

/** A tiny in-memory server for the change endpoints: enough for component tests (decisions move the version). */
/**
 * A change as a list sends it (ADR 0016 §14): its summary (masked, as on the card), each effect's kind as its text,
 * outOfDate null and no "now" - lists do not read the rows. Only the change's own answer carries those.
 */
export function asListItem(c: WireChange): WireChange {
  return {
    ...c,
    outOfDate: null,
    effects: c.effects.map((e) => ({ kind: e.kind, text: e.kind })),
    changes: c.changes.map((r) => ({ ...r, fields: r.fields.map((f) => ({ ...f, now: null })) })),
  };
}

export function fakeServer(initial: WireChange[], opts: { meta?: boolean } = {}) {
  const byId = new Map(initial.map((c) => [c.id, { ...c }]));
  const decide = (c: WireChange, what: string, reason: string | null): WireChange => {
    const next = { ...c, version: c.version + 1, canApprove: false, canWithdraw: false };
    if (what === 'approve') {
      next.approvals = c.approvals + 1;
      next.decisions = [...c.decisions, { approverId: 'priya', approverName: 'Priya', decision: 'Approve', atUtc: '2026-12-09T10:05:00Z', reason, askedQuestions: 0, selfApprovalInDevelopment: false }];
      if (next.approvals >= c.requiredApprovals) next.status = 'Approved';
    } else if (what === 'reject') {
      next.status = 'Rejected';
      next.decisions = [...c.decisions, { approverId: 'priya', approverName: 'Priya', decision: 'Reject', atUtc: '2026-12-09T10:05:00Z', reason, askedQuestions: 0, selfApprovalInDevelopment: false }];
    } else if (what === 'withdraw') next.status = 'Withdrawn';
    else if (what === 'apply') next.status = 'Applied';
    return next;
  };
  const fetch = fakeFetch((req) => {
    const p = req.url.pathname.replace(/^\/vetoable/, '');
    if (p === '/meta') return opts.meta ? json({ apiVersion: '0.1.0', features: { events: false }, me: { id: 'priya', name: 'Priya Raman' } }) : problem(404, 'not-found');
    if (p === '/changesets' && req.method === 'GET') {
      const view = req.url.searchParams.get('view');
      // The statuses asked for, as the server filters them (not with waiting-for-me, which is open ones for me).
      const statuses = (req.url.searchParams.get('status') ?? '').split(',').map((x) => x.trim()).filter(Boolean);
      const items = [...byId.values()].filter((c) =>
        view === 'waiting-for-me' ? c.status === 'Pending' && c.canApprove : statuses.length === 0 || statuses.includes(c.status),
      );
      return json({ items: items.map(asListItem), next: null });
    }
    const m = /^\/changesets\/([^/]+)(?:\/(\w+))?$/.exec(p);
    const c = m ? byId.get(decodeURIComponent(m[1]!)) : undefined;
    if (!m || !c) return problem(404, 'not-found');
    if (!m[2]) return json(c, { headers: { ETag: `"v${c.version}"` } });
    const ifMatch = req.headers.get('If-Match');
    if (ifMatch && ifMatch !== `"v${c.version}"`) return json({ title: 'Moved on', status: 412, detail: 'moved', code: 'version-mismatch', traceId: 't', current: c }, { status: 412, headers: { ETag: `"v${c.version}"` } });
    const next = decide(c, m[2], (req.body as { reason?: string | null } | undefined)?.reason ?? null);
    byId.set(c.id, next);
    return json(next, { headers: { ETag: `"v${next.version}"` } });
  });
  return { fetch, byId, set: (c: WireChange) => byId.set(c.id, c) };
}
