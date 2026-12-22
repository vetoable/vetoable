// The real HTTP client: plain fetch + one EventSource. Same origin, cookie
// "vsbx" set by POST /sandbox/session (HttpOnly; the SPA never reads it).
import {
  ACT_AS_HEADER,
  API_BASE,
  CSRF_HEADER,
  CSRF_VALUE,
  VETOABLE_CSRF_HEADER,
  VETOABLE_CSRF_VALUE,
  ifMatch,
  endpoints,
} from './endpoints';
import {
  normalizeAgentModel,
  normalizeChatAnswer,
  normalizeAgentRun,
  normalizeAgentView,
  normalizeChangeSet,
  normalizeHistory,
  normalizeMeanwhile,
  normalizeOrderDetail,
  normalizeProblem,
  normalizeReveal,
  normalizeSession,
  normalizeSnippets,
  normalizeState,
  normalizeTamper,
  normalizeTrick,
  normalizeVerify,
} from './normalize';
import { SandboxStream, type EventSourceFactory } from './stream';
import type {
  ChatAnswer,
  AgentChangeSetView,
  AgentModel,
  AgentRun,
  ChangeSet,
  HistoryEntry,
  MeanwhileResult,
  NewComplaint,
  OrderDetail,
  PersonId,
  Problem,
  RevealResult,
  SandboxApi,
  SandboxState,
  Session,
  Snippet,
  StreamHandle,
  StreamHandlers,
  TamperResult,
  TrickResult,
  VerifyResult,
} from './types';

export const SLOW_DOWN = 'Slow down a little — try again in a few seconds.';
export const SERVER_BROKE = 'Something broke on our side — Reset fixes it.';

const GUID = /\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b/gi;

/**
 * Library messages use internal words ("ChangeSet", ids). Visitors read plain words: the meaning is kept, the jargon is not.
 */
export function plainWords(detail: string): string {
  if (/may not decide on own ChangeSet/i.test(detail)) return "The person who asked for a change can't approve it — not even through an assistant.";
  const take = /^(\w+) may not take back /i.exec(detail);
  if (take) return `${take[1]!.charAt(0).toUpperCase()}${take[1]!.slice(1)} may not take back this change.`;
  return detail.replace(/\bChangeSets?\b/g, 'change').replace(GUID, 'this change');
}

export const MOVED_ON = 'This change moved on while you were looking — here is how it stands now.';

/** Library problem codes (ADR 0015 §3) in words a visitor reads; forbidden, refused and bad-request keep their detail. */
const CODE_WORDS: Record<string, string> = {
  'csrf-header-missing': 'The page could not prove it is the sandbox itself (a security header was missing). Reload the page.',
  'version-mismatch': MOVED_ON,
  'not-found': 'That change is not there any more, or you may not see it.',
  unauthenticated: 'This sandbox no longer knows who you are. Reload the page.',
  conflict: 'This change was already decided.',
};

export class ApiError extends Error {
  constructor(readonly problem: Problem) {
    super(problem.detail ?? problem.title);
    this.name = 'ApiError';
  }
  get status(): number {
    return this.problem.status;
  }
  get code(): string | undefined {
    return this.problem.code;
  }
  /** The change moved on since the person saw it (412): re-read and show how it stands now. */
  get movedOn(): boolean {
    return this.status === 412 || this.code === 'version-mismatch';
  }
  /** The line shown on screen: server detail in plain words, or a human line for 429/5xx. */
  get display(): string {
    if (this.status === 429) return SLOW_DOWN;
    if (this.status >= 500 || this.status === 0) return SERVER_BROKE;
    const byCode = this.code ? CODE_WORDS[this.code] : undefined;
    return byCode ?? plainWords(this.problem.detail ?? this.problem.title);
  }
}

/** Why a session was gone: the server restarted (cells live in memory), or the cell ended (an hour idle, evicted, reset). */
export type GoneReason = 'restarted' | 'expired';

export interface HttpClientOptions {
  base?: string;
  fetch?: typeof fetch;
  eventSource?: EventSourceFactory;
  /** Called when the old session was gone and a fresh cell was created: why (QA M3) - restarted, or expired, evicted... */
  onExpired?: (reason: GoneReason) => void;
  /** Every answer's X-Sandbox-Cell: the cell the server answered from (QA F2). */
  onCell?: (cellId: string) => void;
  /** Every session answer (start, recovery, reset): the people's tokens for the library's windows come with it. */
  onSession?: (session: Session) => void;
}

interface RequestOptions {
  method?: 'GET' | 'POST';
  body?: unknown;
  as?: PersonId;
  /** The version the person saw: sent as If-Match. */
  version?: number | null;
  /** Internal: do not try to recover from 410 (prevents loops). */
  noRetry?: boolean;
}

export class HttpSandboxApi implements SandboxApi {
  readonly mode = 'live' as const;
  private readonly base: string;
  private readonly doFetch: typeof fetch;
  private readonly esFactory: EventSourceFactory | undefined;
  private readonly onExpired: ((reason: GoneReason) => void) | undefined;
  private readonly onCell: ((cellId: string) => void) | undefined;
  private readonly onSession: ((session: Session) => void) | undefined;

  constructor(opts: HttpClientOptions = {}) {
    this.base = opts.base ?? API_BASE;
    this.doFetch = opts.fetch ?? ((...a) => fetch(...a));
    this.esFactory = opts.eventSource;
    this.onExpired = opts.onExpired;
    this.onCell = opts.onCell;
    this.onSession = opts.onSession;
  }

  private async request<T = unknown>(path: string, opts: RequestOptions = {}): Promise<T> {
    const method = opts.method ?? 'GET';
    const epoch = this.resetEpoch;
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (method === 'POST') {
      headers[CSRF_HEADER] = CSRF_VALUE;
      headers[VETOABLE_CSRF_HEADER] = VETOABLE_CSRF_VALUE;
    }
    if (opts.version != null) headers['If-Match'] = ifMatch(opts.version);
    if (opts.as) headers[ACT_AS_HEADER] = opts.as;
    if (opts.body !== undefined) headers['Content-Type'] = 'application/json';

    let res: Response;
    try {
      res = await this.doFetch(this.base + path, {
        method,
        headers,
        credentials: 'same-origin',
        cache: 'no-store', // never a cached 410 (QA B1)
        body: opts.body === undefined ? undefined : JSON.stringify(opts.body),
      });
    } catch {
      throw new ApiError({ status: 0, title: 'Network error', detail: null });
    }

    // 410: the cell expired. 401 on the sandbox's own API: the cookie no longer opens anything (e.g. the host restarted).
    // Either way: a fresh session, then this request once more (QA B1, M3).
    // A 410 for a request sent before our own reset finished: the old cell is gone, the new cookie is set - just retry.
    if (res.status === 410 && epoch !== this.resetEpoch && !opts.noRetry) return this.request<T>(path, { ...opts, noRetry: true });
    if ((res.status === 410 || (res.status === 401 && path.startsWith('/sandbox/'))) && !opts.noRetry) {
      // Make a new one silently, then retry once; say why the old one is gone (QA M3).
      let reason: GoneReason = 'restarted';
      if (res.status === 410) {
        try {
          reason = (JSON.parse(await res.text()) as { reason?: string }).reason === 'restarted' ? 'restarted' : 'expired';
        } catch {
          reason = 'expired';
        }
      }
      await this.session();
      this.onExpired?.(reason);
      return this.request<T>(path, { ...opts, noRetry: true });
    }

    const cell = res.headers?.get?.('X-Sandbox-Cell');
    if (cell) {
      // Another tab's Reset or Replay moved the cookie to a new sandbox: this tab's windows need its people's tokens, which
      // only a session answer carries (QA pass 6, P1). The session is the live one, so this makes no new sandbox.
      if (this.sessionCell && cell !== this.sessionCell) void this.session().catch(() => undefined);
      this.onCell?.(cell);
    }
    const text = await res.text();
    let body: unknown = null;
    if (text) {
      try {
        body = JSON.parse(text);
      } catch {
        body = null;
      }
    }
    if (!res.ok) {
      const problem = normalizeProblem(res.status, body);
      if (res.status >= 500) console.error('[sandbox] server error', path, problem);
      throw new ApiError(problem);
    }
    return body as T;
  }

  async createSession(): Promise<Session> {
    return normalizeSession(await this.session());
  }

  /**
   * One POST /sandbox/session at a time per page: a read that meets 401/410 while the start is still making the session
   * joins it. Two at once - each without a cookie - would make two cells, and the browser would keep whichever cookie came
   * last (CI flake: a reset later found the other one's cell gone).
   */
  private sessionInFlight: Promise<unknown> | null = null;
  /** The sandbox of the last session answer: the one whose tokens the windows hold. */
  private sessionCell = '';
  private session(): Promise<unknown> {
    this.sessionInFlight ??= this.request(endpoints.session(), { method: 'POST', noRetry: true })
      .then((body) => {
        const session = normalizeSession(body);
        this.sessionCell = session.cellId;
        this.onSession?.(session);
        return body;
      })
      .finally(() => (this.sessionInFlight = null));
    return this.sessionInFlight;
  }

  /** Grows with every reset of ours: a request sent before it may meet the old cell's 410 (QA B1). */
  private resetEpoch = 0;

  async reset(opts: { replay?: boolean } = {}): Promise<Session> {
    const session = normalizeSession(await this.request(endpoints.reset(), { method: 'POST', body: opts.replay ? { replay: true } : undefined }));
    this.resetEpoch++;
    this.sessionCell = session.cellId;
    this.onSession?.(session);
    return session;
  }

  async getState(): Promise<SandboxState> {
    return normalizeState(await this.request(endpoints.state()));
  }

  async order(orderId: number): Promise<OrderDetail> {
    return normalizeOrderDetail(await this.request(endpoints.order(orderId)));
  }

  async orderHistory(orderId: number): Promise<HistoryEntry[]> {
    const body = await this.request<unknown>(endpoints.orderHistory(orderId));
    return (Array.isArray(body) ? body : []).map(normalizeHistory);
  }

  async changeset(id: string): Promise<ChangeSet> {
    return normalizeChangeSet(await this.request(endpoints.changeset(id)));
  }

  async agentRun(complaintId: string): Promise<AgentRun> {
    return normalizeAgentRun(await this.request(endpoints.agentRun(complaintId)));
  }

  async snippets(): Promise<Snippet[]> {
    return normalizeSnippets(await this.request(endpoints.snippets()));
  }

  async chat(orderId: number, text: string): Promise<ChatAnswer> {
    return normalizeChatAnswer(await this.request(endpoints.chat(), { method: 'POST', body: { orderId, text } }));
  }

  async fileComplaint(c: NewComplaint): Promise<{ complaintId: string }> {
    const body = await this.request<{ complaintId?: number | string }>(endpoints.complaints(), { method: 'POST', body: c });
    return { complaintId: String(body?.complaintId ?? '') };
  }

  async approve(id: string, as: PersonId, version: number | null): Promise<void> {
    await this.request(endpoints.approve(id), { method: 'POST', as, version });
  }

  async reject(id: string, as: PersonId, reason: string, version: number | null): Promise<void> {
    await this.request(endpoints.reject(id), { method: 'POST', as, body: { reason }, version });
  }

  async withdraw(id: string, as: PersonId, version: number | null): Promise<void> {
    await this.request(endpoints.withdraw(id), { method: 'POST', as, version });
  }

  async takeBack(id: string, as: PersonId, version: number | null): Promise<void> {
    await this.request(endpoints.takeBack(id), { method: 'POST', as, version });
  }

  async verify(): Promise<VerifyResult> {
    return normalizeVerify(await this.request(endpoints.verify()));
  }

  async meanwhile(orderId: number, amount: number): Promise<MeanwhileResult> {
    return normalizeMeanwhile(await this.request(endpoints.meanwhile(), { method: 'POST', body: { orderId, amount } }));
  }

  async tamper(): Promise<TamperResult> {
    return normalizeTamper(await this.request(endpoints.tamper(), { method: 'POST' }));
  }

  async breakTrick(): Promise<TrickResult> {
    return normalizeTrick(await this.request(endpoints.breakTrick(), { method: 'POST' }));
  }

  async breakReveal(): Promise<RevealResult> {
    return normalizeReveal(await this.request(endpoints.breakReveal(), { method: 'POST' }));
  }

  async agentModel(): Promise<AgentModel> {
    return normalizeAgentModel(await this.request(endpoints.agentModel()));
  }

  async changesetForAgent(id: string): Promise<AgentChangeSetView> {
    return normalizeAgentView(await this.request(endpoints.changesetForAgent(id)));
  }

  openStream(handlers: StreamHandlers, lastEventId: number, cellId = ''): StreamHandle {
    return new SandboxStream(handlers, lastEventId, this.esFactory, this.base, cellId);
  }
}
