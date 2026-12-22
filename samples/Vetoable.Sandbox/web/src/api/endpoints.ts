// The one file to edit when the server's final endpoint list arrives.
// Paths are relative to API_BASE (same origin in production).

export const API_BASE: string = (import.meta.env.VITE_API_BASE as string | undefined) ?? '';

const enc = encodeURIComponent;

export const endpoints = {
  session: () => '/sandbox/session', // POST
  reset: () => '/sandbox/reset', // POST
  state: () => '/sandbox/state', // GET
  stream: () => '/sandbox/stream', // GET, text/event-stream
  complaints: () => '/sandbox/complaints', // POST
  chat: () => '/sandbox/chat', // POST { orderId, text } → { understood, complaintId, asked, reply, suggestions }
  order: (id: number) => `/sandbox/orders/${id}`, // GET, with lines
  orderHistory: (id: number) => `/sandbox/orders/${id}/history`, // GET
  agentRun: (complaintId: string) => `/sandbox/agents/runs/${enc(complaintId)}`, // GET
  verify: () => '/sandbox/verify', // GET
  meanwhile: () => '/sandbox/meanwhile', // POST { orderId, amount } (body optional: $20 on 10249)
  breakTrick: () => '/sandbox/break/trick', // POST, answers when the assistant is done
  breakReveal: () => '/sandbox/break/reveal', // POST, answers when the assistant is done
  snippets: () => '/sandbox/snippets', // GET, no session needed
  tamper: () => '/sandbox/tamper', // POST
  agentModel: () => '/sandbox/agent/model', // GET
  changesetForAgent: (id: string) => `/sandbox/changesets/${enc(id)}/agent`, // GET
  // Library endpoints, as shipped by MapVetoableChangeSets().
  changeset: (id: string) => `/vetoable/changesets/${enc(id)}`, // GET
  approve: (id: string) => `/vetoable/changesets/${enc(id)}/approve`, // POST
  reject: (id: string) => `/vetoable/changesets/${enc(id)}/reject`, // POST { reason }
  withdraw: (id: string) => `/vetoable/changesets/${enc(id)}/withdraw`, // POST
  takeBack: (id: string) => `/vetoable/changesets/${enc(id)}/revert`, // POST
} as const;

/** Header that says which sandbox person is acting. */
export const ACT_AS_HEADER = 'X-Sandbox-As';
/** CSRF guard: a cross-site form cannot set a custom header. */
export const CSRF_HEADER = 'X-Requested-With';
export const CSRF_VALUE = 'vetoable-sandbox';
/** The library's own CSRF header (ADR 0015 §4). Both are sent, so the client works before and after that API change. */
export const VETOABLE_CSRF_HEADER = 'X-Vetoable-Request';
export const VETOABLE_CSRF_VALUE = '1';
/** "v{version}" – the ETag the library gives a change (ADR 0015 §5). */
export const ifMatch = (version: number) => `"v${version}"`;

/** Query parameter used when we must open a new EventSource ourselves and
 *  cannot send the Last-Event-ID header (EventSource has no header API). */
export const RESUME_QUERY = 'lastEventId';

/** SSE event names the stream sends (the `event:` field). */
export const STREAM_EVENTS = ['feed', 'changeset', 'order', 'history', 'cell', 'resync'] as const;
