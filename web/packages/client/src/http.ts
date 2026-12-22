// Requests to /vetoable/*: fetch with the library's rules. Carried over from the sandbox client (api/client.ts), pointed
// at the library: X-Vetoable-Request on every write (ADR 0015 §4), If-Match "v{version}" on decisions (§5), problem
// details with a stable code, cookie or token sign-in (design §8). The client never stores a token and never writes one
// into the DOM.
import { CSRF_HEADER, CSRF_VALUE, fillPath, ifMatch, type EndpointDef } from './endpoints.js';
import { normalizeProblem } from './normalize.js';
import type { Problem } from './types.js';

/** cookie (default): the app's own session, same origin. token: called before each request and once more after a 401. */
export type AuthConfig = 'cookie' | { token: () => string | Promise<string> };

/**
 * Codes the windows translate: the server's (VetoableProblem.code) plus the client's own for answers without one.
 * network: no answer at all · too-many-requests: 429 · server: 5xx · http-error: any other status without a code.
 */
export type ErrorCode =
  | 'unauthenticated'
  | 'not-found'
  | 'bad-request'
  | 'forbidden'
  | 'conflict'
  | 'refused'
  | 'unavailable'
  | 'csrf-header-missing'
  | 'version-mismatch'
  | 'rate-limited'
  | 'misconfigured'
  | 'network'
  | 'too-many-requests'
  | 'server'
  | 'http-error'
  | (string & { readonly __code?: never });

export class ApiError extends Error {
  constructor(readonly problem: Problem) {
    super(problem.detail ?? problem.title);
    this.name = 'ApiError';
  }
  get status(): number {
    return this.problem.status;
  }
  /** The server's code when it sent one; otherwise derived from the status. */
  get code(): ErrorCode {
    if (this.problem.code) return this.problem.code;
    const s = this.status;
    if (s === 0) return 'network';
    if (s === 401) return 'unauthenticated';
    if (s === 403) return 'forbidden';
    if (s === 404) return 'not-found';
    if (s === 409) return 'conflict';
    if (s === 412) return 'version-mismatch';
    if (s === 429) return 'too-many-requests';
    if (s >= 500) return 'server';
    return 'http-error';
  }
  /** 412: the change moved on since the person saw it; nothing was done. */
  get movedOn(): boolean {
    return this.status === 412 || this.code === 'version-mismatch';
  }
  get traceId(): string | null {
    return this.problem.traceId;
  }
}

export interface TransportOptions {
  baseUrl: string;
  auth: AuthConfig;
  fetch?: typeof fetch;
  /** Sent with every request (the read-only console's marker). */
  headers?: Readonly<Record<string, string>>;
}

export interface Call {
  params?: Readonly<Record<string, string>>;
  query?: Readonly<Record<string, string | number | null | undefined>>;
  body?: unknown;
  /** The version the person saw: sent as If-Match (only on endpoints that take it). */
  version?: number;
  signal?: AbortSignal;
}

export interface Answer<T = unknown> {
  status: number;
  body: T;
  etag: string | null;
  /** The answer as the server wrote it (JSON lines, say). */
  text: string;
}

export class Transport {
  readonly baseUrl: string;
  private readonly auth: AuthConfig;
  private readonly doFetch: typeof fetch;
  private readonly extra: Readonly<Record<string, string>>;

  constructor(opts: TransportOptions) {
    this.baseUrl = opts.baseUrl.replace(/\/+$/, '');
    this.auth = opts.auth;
    this.extra = opts.headers ?? {};
    const f = opts.fetch;
    this.doFetch = f ? (...a) => f(...a) : (...a) => fetch(...a);
  }

  url(def: EndpointDef, call: Pick<Call, 'params' | 'query'> = {}): string {
    let u = this.baseUrl + fillPath(def.path, call.params);
    const q = new URLSearchParams();
    for (const [k, v] of Object.entries(call.query ?? {})) if (v !== undefined && v !== null && v !== '') q.set(k, String(v));
    const s = q.toString();
    if (s) u += (u.includes('?') ? '&' : '?') + s;
    return u;
  }

  /** The Authorization header for token sign-in (also used by the event stream reader); null with cookies. */
  async authorization(): Promise<string | null> {
    if (this.auth === 'cookie') return null;
    return `Bearer ${await this.auth.token()}`;
  }

  async send<T = unknown>(def: EndpointDef, call: Call = {}): Promise<Answer<T>> {
    const first = await this.once<T>(def, call, 'application/json');
    if (first.retry401) return (await this.once<T>(def, call, 'application/json')).answer();
    return first.answer();
  }

  /**
   * A read whose answer is a stream (the audit export's JSON lines): the body is handed over unread, so a large answer never
   * has to fit in memory. Errors are still problem details.
   */
  async stream(def: EndpointDef, call: Call = {}): Promise<ReadableStream<Uint8Array>> {
    const accept = 'application/x-ndjson, application/problem+json';
    let res = await this.fetchOnce(def, call, accept);
    if (res.status === 401 && this.auth !== 'cookie') res = await this.fetchOnce(def, call, accept);
    if (!res.ok || !res.body) {
      const text = await res.text().catch(() => '');
      let body: unknown = null;
      try {
        body = text ? JSON.parse(text) : null;
      } catch {
        body = null;
      }
      throw new ApiError(normalizeProblem(res.ok ? 0 : res.status, body));
    }
    return res.body;
  }

  private async once<T>(def: EndpointDef, call: Call, accept: string): Promise<{ retry401: boolean; answer: () => Answer<T> }> {
    const res = await this.fetchOnce(def, call, accept);
    const text = await res.text();
    let body: unknown = null;
    if (text) {
      try {
        body = JSON.parse(text);
      } catch {
        body = null;
      }
    }
    // Token sign-in: one fresh token and one more try (design §11, "token expired").
    const retry401 = res.status === 401 && this.auth !== 'cookie';
    return {
      retry401,
      answer: () => {
        if (!res.ok) throw new ApiError(normalizeProblem(res.status, body));
        return { status: res.status, body: body as T, etag: res.headers.get('ETag'), text };
      },
    };
  }

  private async fetchOnce(def: EndpointDef, call: Call, accept: string): Promise<Response> {
    const headers: Record<string, string> = { ...this.extra, Accept: accept };
    // Sent on every write, whatever the sign-in: harmless with tokens, required with cookies (ADR 0015 §4).
    if (def.method !== 'GET') headers[CSRF_HEADER] = CSRF_VALUE;
    if (def.ifMatch && call.version !== undefined) headers['If-Match'] = ifMatch(call.version);
    if (call.body !== undefined) headers['Content-Type'] = 'application/json';
    const authz = await this.authorization();
    if (authz) headers.Authorization = authz;

    try {
      return await this.doFetch(this.url(def, call), {
        method: def.method,
        headers,
        credentials: this.auth === 'cookie' ? 'same-origin' : 'omit',
        body: call.body === undefined ? undefined : JSON.stringify(call.body),
        signal: call.signal,
      });
    } catch (e) {
      if (call.signal?.aborted) throw e;
      throw new ApiError({ status: 0, title: 'Network error', detail: null, code: null, traceId: null });
    }
  }
}
