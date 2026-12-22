// One SSE stream per tab: GET /sandbox/stream.
//
// Resume rules:
//  * every event carries `id:` – a number that only grows inside a cell;
//  * the URL always carries the cursor, 0 included: the browser reconnects by itself to the same URL and sends Last-Event-ID
//    only once an event with an id has arrived; before that, ?lastEventId= is the only cursor, and a reconnect without one
//    would start "from now" and lose what happened while the link was down (the tab that pressed Reset, CI 15.12);
//  * the URL also names the cell the cursor belongs to (?cell=): a cursor from another cell (an old stream reconnecting
//    with the new cookie after another tab's Reset) gets a resync, never a resume that skips the new cell's first events;
//  * if the browser gives up (readyState CLOSED, e.g. a 502 from a proxy), we
//    open a new EventSource with ?lastEventId=N, because EventSource cannot
//    set headers;
//  * events with an id we have already seen are dropped (no duplicates);
//  * a `resync` event means the server cannot replay that far back: the app
//    re-reads /sandbox/state and calls resumeFrom(snapshot.lastEventId);
//  * "Reconnecting…" is reported only after the link is down for 3 s.
import { API_BASE, RESUME_QUERY, STREAM_EVENTS, endpoints } from './endpoints';
import { normalizeChangeSet, normalizeFeedItem, normalizeHistory, normalizeOrder } from './normalize';
import type { StreamEvent, StreamHandle, StreamHandlers } from './types';

/** The part of EventSource we use; tests pass a fake. */
export interface EventSourceLike {
  readonly readyState: number;
  onopen: ((ev: Event) => unknown) | null;
  onerror: ((ev: Event) => unknown) | null;
  addEventListener(type: string, listener: (ev: MessageEvent) => void): void;
  close(): void;
}
export type EventSourceFactory = (url: string) => EventSourceLike;

const CLOSED = 2;
export const RECONNECT_NOTICE_MS = 3000;
const BACKOFF_MS = [1000, 2000, 4000, 8000, 10000];
/** After this many failed opens in a row the stream stops and says so; the visitor can try again. */
export const MAX_REOPENS = 6;

/**
 * This page's own id on the stream: the server counts tabs, not connections - a tab that reconnects (after a Replay, a
 * network blip, a slow phone's retries) replaces its own stream and never pauses another tab.
 */
export const TAB_ID: string = Math.random().toString(36).slice(2, 12);

export function streamUrl(base: string, lastEventId: number, cellId = ''): string {
  const cell = cellId ? `&cell=${encodeURIComponent(cellId)}` : '';
  return `${base}${endpoints.stream()}?tab=${TAB_ID}${cell}&${RESUME_QUERY}=${lastEventId}`;
}

export function parseStreamEvent(type: string, id: number, data: string): StreamEvent | null {
  const json: unknown = data === '' ? null : JSON.parse(data);
  switch (type) {
    case 'feed':
      return { type, id, data: normalizeFeedItem(json) };
    case 'changeset':
      // The library publishes CloudEvents; accept either the envelope or the bare object.
      return {
        type,
        id,
        data: normalizeChangeSet(
          json && typeof json === 'object' && 'specversion' in json ? (json as unknown as { data: unknown }).data : json,
        ),
      };
    case 'order':
      return { type, id, data: normalizeOrder(json) };
    case 'history':
      return { type, id, data: normalizeHistory(json) };
    case 'cell': {
      const r = json && typeof json === 'object' ? (json as { reason?: string }).reason : undefined;
      const reason = r === 'expired' || r === 'evicted' || r === 'superseded' || r === 'replay' ? r : 'reset';
      return { type, id, data: { reason } };
    }
    case 'resync':
      return { type, id, data: null };
    default:
      return null;
  }
}

export class SandboxStream implements StreamHandle {
  private es: EventSourceLike | null = null;
  private lastId: number;
  private downTimer: ReturnType<typeof setTimeout> | null = null;
  private reopenTimer: ReturnType<typeof setTimeout> | null = null;
  private reportedDown = false;
  private failures = 0;
  private closed = false;

  constructor(
    private readonly handlers: StreamHandlers,
    lastEventId: number,
    private readonly factory: EventSourceFactory = (url) => new EventSource(url, { withCredentials: true }),
    private readonly base: string = API_BASE,
    /** The cell the cursor belongs to: the server answers a cursor from another cell with a resync. */
    private readonly cellId: string = '',
  ) {
    this.lastId = lastEventId;
    this.open();
  }

  get lastEventId(): number {
    return this.lastId;
  }

  resumeFrom(lastEventId: number): void {
    this.lastId = lastEventId;
  }

  close(): void {
    this.closed = true;
    this.clearTimers();
    this.es?.close();
    this.es = null;
  }

  reopen(): void {
    this.clearTimers();
    this.es?.close();
    this.closed = false;
    this.failures = 0;
    this.reportedDown = false;
    this.open();
  }

  /** Stop for good (until reopen) and tell the app why. */
  private stop(state: 'failed' | 'superseded'): void {
    this.closed = true;
    this.clearTimers();
    this.es?.close();
    this.es = null;
    this.reportedDown = false;
    this.handlers.onConnection(state);
  }

  private open(): void {
    if (this.closed) return;
    const es = this.factory(streamUrl(this.base, this.lastId, this.cellId));
    this.es = es;
    es.onopen = () => {
      this.failures = 0;
      this.markUp();
    };
    es.onerror = () => {
      this.markDown();
      if (es.readyState === CLOSED && !this.closed) {
        es.close();
        if (this.failures >= MAX_REOPENS) {
          this.stop('failed');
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
    for (const type of STREAM_EVENTS) {
      es.addEventListener(type, (ev) => this.receive(type, ev));
    }
  }

  private receive(type: string, ev: MessageEvent): void {
    // First, before the duplicate check: this frame has no id, so EventSource repeats the previous id on it.
    if (type === 'cell' && typeof ev.data === 'string' && ev.data.includes('"superseded"')) {
      this.stop('superseded'); // a newer tab of this sandbox took over; nothing to resume
      return;
    }
    this.markUp();
    const id = Number(ev.lastEventId);
    const hasId = ev.lastEventId !== '' && Number.isFinite(id);
    if (hasId && id <= this.lastId && type !== 'resync') return; // already applied
    if (hasId) this.lastId = Math.max(this.lastId, id);
    if (type === 'resync') {
      this.handlers.onResync();
      return;
    }
    let parsed: StreamEvent | null;
    try {
      parsed = parseStreamEvent(type, hasId ? id : this.lastId, typeof ev.data === 'string' ? ev.data : '');
    } catch {
      return; // a broken event must not kill the page
    }
    if (parsed) this.handlers.onEvent(parsed);
  }

  private markDown(): void {
    if (this.downTimer || this.reportedDown) return;
    this.downTimer = setTimeout(() => {
      this.downTimer = null;
      this.reportedDown = true;
      this.handlers.onConnection('reconnecting');
    }, RECONNECT_NOTICE_MS);
  }

  private markUp(): void {
    if (this.downTimer) {
      clearTimeout(this.downTimer);
      this.downTimer = null;
    }
    if (this.reportedDown) {
      this.reportedDown = false;
      this.handlers.onConnection('open');
    }
  }

  private clearTimers(): void {
    if (this.downTimer) clearTimeout(this.downTimer);
    if (this.reopenTimer) clearTimeout(this.reopenTimer);
    this.downTimer = this.reopenTimer = null;
  }
}
