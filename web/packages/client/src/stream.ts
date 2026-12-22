// One SSE stream per page and configuration: GET /vetoable/events (design §7, rule U4). Carried over from the sandbox's
// stream (api/stream.ts) and aligned with E3's contract:
//  * every message carries `id:` = the audit Seq, which only grows; the id of every message counts, a block with only an id
//    too (it moves the cursor past entries this person may not see);
//  * while the browser reconnects by itself it sends Last-Event-ID for us;
//  * if the reader gives up (readyState CLOSED, e.g. a 502 from a proxy), we open a new one after a backoff: the fetch reader
//    sends Last-Event-ID; a new EventSource cannot, so it carries ?lastEventId=N and the client re-reads after `ready`;
//  * a `changeset` with an id already seen is dropped (no duplicates);
//  * "Reconnecting…" is reported only after the link has been down for 3 s;
//  * after MAX_REOPENS failed opens in a row, or `evicted`, the stream closes for good and the client polls.
// Token sign-in cannot use EventSource (no headers): fetchEventSource reads the same stream with fetch.
import { parseStreamEvent } from './normalize.js';
import { RESUME_QUERY, STREAM_EVENT_NAMES, type StreamEvent } from './shapes.js';

/** The part of EventSource the stream uses; tests and token sign-in pass their own. */
export interface EventSourceLike {
  readonly readyState: number;
  onopen: ((ev: Event) => unknown) | null;
  onerror: ((ev: Event) => unknown) | null;
  addEventListener(type: string, listener: (ev: MessageEvent) => void): void;
  close(): void;
}
/** Opens a reader at url, resuming after lastEventId (0: from now). */
export type EventSourceFactory = (url: string, lastEventId: number) => EventSourceLike;

const CLOSED = 2;
export const RECONNECT_NOTICE_MS = 3000;
const BACKOFF_MS = [1000, 2000, 4000, 8000, 10000];
export const MAX_REOPENS = 6;
/** The server pings every 15 s; this long without a byte means the link is dead (E3's contract). */
export const SILENCE_MS = 30_000;
/** The fetch reader reports a block with only an id under this name. */
const ID_ONLY = 'message';

export type StreamState = 'open' | 'reconnecting' | 'stopped';

export interface StreamHandlers {
  onEvent(e: StreamEvent): void;
  /** open (again) · reconnecting (down for 3 s) · stopped (gave up, or evicted): poll instead. */
  onState(state: StreamState): void;
}

export function streamUrl(url: string, lastEventId: number): string {
  return lastEventId > 0 ? `${url}${url.includes('?') ? '&' : '?'}${RESUME_QUERY}=${lastEventId}` : url;
}

export class EventStream {
  private es: EventSourceLike | null = null;
  private lastId: number;
  private downTimer: ReturnType<typeof setTimeout> | null = null;
  private reopenTimer: ReturnType<typeof setTimeout> | null = null;
  private reportedDown = false;
  private failures = 0;
  private closed = false;

  constructor(
    private readonly url: string,
    private readonly handlers: StreamHandlers,
    private readonly factory: EventSourceFactory,
    lastEventId = 0,
  ) {
    this.lastId = lastEventId;
    this.open();
  }

  get lastEventId(): number {
    return this.lastId;
  }

  get isClosed(): boolean {
    return this.closed;
  }

  close(): void {
    this.closed = true;
    this.clearTimers();
    this.es?.close();
    this.es = null;
  }

  /** Open again (the browser came back online), resuming from the last id. */
  reopen(): void {
    this.clearTimers();
    this.es?.close();
    this.closed = false;
    this.failures = 0;
    this.reportedDown = false;
    this.open();
  }

  private stop(): void {
    this.close();
    this.reportedDown = false;
    this.handlers.onState('stopped');
  }

  private open(): void {
    if (this.closed) return;
    const es = this.factory(streamUrl(this.url, this.lastId), this.lastId);
    this.es = es;
    es.onopen = () => {
      this.failures = 0;
      this.markUp();
    };
    es.onerror = () => {
      if (this.es !== es) return;
      this.markDown();
      if (es.readyState === CLOSED && !this.closed) {
        es.close();
        if (this.failures >= MAX_REOPENS) {
          this.stop();
          return;
        }
        const delay = BACKOFF_MS[Math.min(this.failures, BACKOFF_MS.length - 1)] ?? 10000;
        this.failures++;
        this.reopenTimer = setTimeout(() => {
          this.reopenTimer = null;
          this.open();
        }, delay);
      }
    };
    for (const name of [...STREAM_EVENT_NAMES, ID_ONLY]) es.addEventListener(name, (ev) => this.receive(es, name, ev));
  }

  private receive(es: EventSourceLike, name: string, ev: MessageEvent): void {
    if (this.closed || this.es !== es) return;
    this.markUp();
    if (name === 'evicted') {
      // This person opened more than 8 streams and this is the oldest: close, or the browser would reconnect and evict
      // another tab; poll instead.
      this.stop();
      return;
    }
    const id = Number(ev.lastEventId);
    const hasId = ev.lastEventId !== '' && ev.lastEventId != null && Number.isFinite(id);
    if ((name === 'changeset' || name === 'question') && hasId && id <= this.lastId) return; // already delivered
    if (hasId && id > this.lastId) this.lastId = id;
    if (name === ID_ONLY) return; // only moves the cursor
    let parsed: StreamEvent | null;
    try {
      parsed = parseStreamEvent(name, hasId ? String(id) : '', typeof ev.data === 'string' ? ev.data : '');
    } catch {
      return; // a broken frame must not kill the page
    }
    if (parsed) this.handlers.onEvent(parsed);
  }

  private markDown(): void {
    if (this.downTimer || this.reportedDown) return;
    this.downTimer = setTimeout(() => {
      this.downTimer = null;
      this.reportedDown = true;
      this.handlers.onState('reconnecting');
    }, RECONNECT_NOTICE_MS);
  }

  private markUp(): void {
    if (this.downTimer) {
      clearTimeout(this.downTimer);
      this.downTimer = null;
    }
    if (this.reportedDown) {
      this.reportedDown = false;
      this.handlers.onState('open');
    }
  }

  private clearTimers(): void {
    if (this.downTimer) clearTimeout(this.downTimer);
    if (this.reopenTimer) clearTimeout(this.reopenTimer);
    this.downTimer = this.reopenTimer = null;
  }
}

/**
 * An EventSource made of fetch, for token sign-in (EventSource cannot send Authorization or Last-Event-ID). It does not
 * reconnect by itself: on any end - including SILENCE_MS without a byte - it reports CLOSED, and EventStream reopens it
 * with the last id. A block with only an id is dispatched as "message" with empty data, so the cursor moves past it.
 */
export function fetchEventSource(
  url: string,
  headers: () => Promise<Record<string, string>>,
  doFetch: typeof fetch = (...a) => fetch(...a),
  silenceMs = SILENCE_MS,
): EventSourceLike {
  const listeners = new Map<string, Set<(ev: MessageEvent) => void>>();
  const ctl = new AbortController();
  let silence: ReturnType<typeof setTimeout> | null = null;
  const src: EventSourceLike & { readyState: number } = {
    readyState: 0,
    onopen: null,
    onerror: null,
    addEventListener(type, l) {
      let set = listeners.get(type);
      if (!set) listeners.set(type, (set = new Set()));
      set.add(l);
    },
    close() {
      src.readyState = CLOSED;
      if (silence) clearTimeout(silence);
      ctl.abort();
    },
  };
  const fail = () => {
    if (silence) clearTimeout(silence);
    if (src.readyState === CLOSED && ctl.signal.aborted) return;
    src.readyState = CLOSED;
    ctl.abort();
    src.onerror?.(new Event('error'));
  };
  const alive = () => {
    if (silence) clearTimeout(silence);
    silence = setTimeout(fail, silenceMs);
  };
  const dispatch = (name: string, data: string, id: string) => {
    const ev = new MessageEvent(name, { data, lastEventId: id });
    for (const l of [...(listeners.get(name) ?? [])]) l(ev);
  };
  void (async () => {
    try {
      const res = await doFetch(url, { headers: { Accept: 'text/event-stream', ...(await headers()) }, signal: ctl.signal, credentials: 'omit' });
      if (!res.ok || !res.body) return fail();
      src.readyState = 1;
      src.onopen?.(new Event('open'));
      alive();
      const reader = res.body.pipeThrough(new TextDecoderStream()).getReader();
      let buf = '';
      let lastId = '';
      for (;;) {
        const { value, done } = await reader.read();
        if (done) break;
        alive(); // a ': ping' comment counts
        buf += value;
        let cut: number;
        while ((cut = buf.search(/\r?\n\r?\n/)) >= 0) {
          const frame = buf.slice(0, cut);
          buf = buf.slice(cut).replace(/^\r?\n\r?\n/, '');
          let name = ID_ONLY;
          let sawId = false;
          const data: string[] = [];
          for (const line of frame.split(/\r?\n/)) {
            if (line.startsWith(':')) continue;
            const i = line.indexOf(':');
            const k = i < 0 ? line : line.slice(0, i);
            const v = i < 0 ? '' : line.slice(i + 1).replace(/^ /, '');
            if (k === 'event') name = v;
            else if (k === 'data') data.push(v);
            else if (k === 'id') {
              lastId = v;
              sawId = true;
            }
          }
          if (data.length > 0 || name !== ID_ONLY || sawId) dispatch(name, data.join('\n'), lastId);
        }
      }
      fail();
    } catch {
      fail();
    }
  })();
  return src;
}
