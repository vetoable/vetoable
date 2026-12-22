// Live updates: one stream per client (U4), opened while some window listens. The contract of /vetoable/events (E3):
//  * until the stream says `ready` the client polls; on every `ready` it re-reads what windows show (snapshots after ready),
//    the lists included even when no change is shown yet: a stream starts "from now", so this re-read is what covers the
//    time between a window's first read and the stream's start, or a drop before the first `ready` (an empty inbox would
//    otherwise miss a change made in between until the next event);
//  * a re-read that fails for a passing reason (no answer, 429, 5xx) is tried again a few times with backoff: one lost
//    request must not leave a window on an old copy while the stream is open and nothing polls;
//  * `changeset` {changeSetId, version}: re-read that change with this person's rights when the copy here is older, and tell
//    the lists - never take a status or a flag from the event (U3);
//  * `resync`: re-read everything open, keep the stream;
//  * `evicted`: close for good (an EventSource left open would reconnect and evict another tab) and poll every 30 s;
//  * the stream gone for good, or no /meta saying events are off: poll every 30 s.
// Coming back online or to a tab hidden for a while re-reads too.
import type { Core } from './core.js';
import { type StreamEvent } from './shapes.js';
import { endpoints } from './endpoints.js';
import { ApiError } from './http.js';
import { readMeta, getChangeSet } from './reads.js';
import { EventStream, fetchEventSource, type EventSourceFactory, type StreamState } from './stream.js';
import type { ConnectionState } from './types.js';

export const POLL_MS = 30_000;
export const STALE_AFTER_MS = 60_000;
/** Waits between the tries of a re-read that failed for a passing reason. */
export const REREAD_BACKOFF_MS = [500, 1000, 2000];

/** No answer, 429 or 5xx: worth another try. A 404 (gone), 401 or 403 is the answer. */
function passing(e: unknown): boolean {
  if (!(e instanceof ApiError)) return true;
  return e.status === 0 || e.status === 429 || e.status >= 500;
}

export class Live {
  private stream: EventStream | null = null;
  private pollTimer: ReturnType<typeof setInterval> | null = null;
  private users = 0;
  private started = false;
  private lastRefresh = Date.now();
  private stateNow: ConnectionState = 'connecting';
  private readonly stateListeners = new Set<(s: ConnectionState) => void>();
  private readonly onOnline = () => this.cameOnline();
  private readonly onOffline = () => this.setState('offline');
  private readonly onVisible = () => {
    if (document.visibilityState === 'visible' && Date.now() - this.lastRefresh > (this.core.opts.staleAfterMs ?? STALE_AFTER_MS)) void this.refreshAll();
  };

  constructor(private readonly core: Core) {}

  get connection(): ConnectionState {
    return this.stateNow;
  }

  onConnection(listener: (s: ConnectionState) => void): () => void {
    this.stateListeners.add(listener);
    return () => this.stateListeners.delete(listener);
  }

  /** A window starts listening; the stream opens with the first. Returns the release (the stream closes 1 s after the last). */
  retain(): () => void {
    this.users++;
    if (!this.started) this.start();
    let done = false;
    return () => {
      if (done) return;
      done = true;
      this.users--;
      setTimeout(() => {
        if (this.users === 0) this.close();
      }, 1000);
    };
  }

  async refreshAll(): Promise<void> {
    this.lastRefresh = Date.now();
    await Promise.all(this.core.cache.watched().map((id) => this.reread(id)));
    this.core.listsMayHaveChanged();
  }

  /** One change again with this person's rights; a passing failure is tried again with backoff, never thrown. */
  private async reread(id: string): Promise<void> {
    for (let attempt = 0; ; attempt++) {
      if (!this.started) return; // closed, also while a backoff slept: no read after close()
      try {
        await getChangeSet(this.core, id);
        return;
      } catch (e) {
        if (!passing(e) || attempt >= REREAD_BACKOFF_MS.length) return;
        await new Promise((r) => setTimeout(r, REREAD_BACKOFF_MS[attempt]));
      }
    }
  }

  close(): void {
    this.stream?.close();
    this.stream = null;
    this.stopPolling();
    this.core.stopTimers();
    this.started = false;
    if (typeof window !== 'undefined') {
      window.removeEventListener('online', this.onOnline);
      window.removeEventListener('offline', this.onOffline);
      document.removeEventListener('visibilitychange', this.onVisible);
    }
  }

  private start(): void {
    this.started = true;
    if (typeof window !== 'undefined') {
      window.addEventListener('online', this.onOnline);
      window.addEventListener('offline', this.onOffline);
      document.addEventListener('visibilitychange', this.onVisible);
    }
    this.startPolling('connecting'); // until the stream says ready
    void readMeta(this.core).then(
      (meta) => {
        if (!this.started) return;
        if (meta?.features.events !== false) this.openStream();
        else this.setState('polling');
      },
      () => this.started && this.openStream(),
    );
  }

  private factory(): EventSourceFactory {
    const opts = this.core.opts;
    if (opts.eventSource) return opts.eventSource;
    if (opts.auth && opts.auth !== 'cookie') {
      return (url, lastEventId) =>
        fetchEventSource(
          url,
          async (): Promise<Record<string, string>> => {
            const a = await this.core.transport.authorization(); // a fresh token for every (re)connect
            return { ...(a ? { Authorization: a } : {}), ...(lastEventId > 0 ? { 'Last-Event-ID': String(lastEventId) } : {}) };
          },
          opts.fetch,
        );
    }
    return (url) => new EventSource(url, { withCredentials: true }) as unknown as ReturnType<EventSourceFactory>;
  }

  private openStream(): void {
    const url = this.core.transport.url(endpoints.events);
    this.stream = new EventStream(url, { onEvent: (e) => this.onEvent(e), onState: (s) => this.onStreamState(s) }, this.factory());
  }

  private onStreamState(s: StreamState): void {
    if (s === 'reconnecting') this.setState('reconnecting');
    else if (s === 'stopped') {
      this.stream = null;
      this.startPolling();
    }
  }

  private onEvent(e: StreamEvent): void {
    if (e.kind === 'ready') {
      this.stopPolling();
      this.setState('open');
      // Snapshots after ready: what windows read before the stream started may have moved since - the lists too.
      void this.refreshAll();
    } else if (e.kind === 'change') {
      const held = this.core.cache.get(e.changeSetId);
      const shown = this.core.cache.watched().includes(e.changeSetId);
      if ((held && held.version < e.version) || (!held && shown)) void this.reread(e.changeSetId);
      this.core.listsMayHaveChanged();
    } else if (e.kind === 'question') {
      // No text in the event: the card's count and the thread are re-read with this person's rights. Asking moves no version.
      if (this.core.cache.watched().includes(e.changeSetId)) void this.reread(e.changeSetId);
      this.core.questionAsked(e.changeSetId);
    } else if (e.kind === 'resync') void this.refreshAll();
    else if (e.kind === 'evicted') {
      this.stream = null;
      this.startPolling();
    }
  }

  private startPolling(state: ConnectionState = 'polling'): void {
    this.setState(typeof navigator !== 'undefined' && navigator.onLine === false ? 'offline' : state);
    if (this.pollTimer) return;
    this.pollTimer = setInterval(() => void this.refreshAll(), this.core.opts.pollMs ?? POLL_MS);
  }

  private stopPolling(): void {
    if (this.pollTimer) clearInterval(this.pollTimer);
    this.pollTimer = null;
  }

  private cameOnline(): void {
    this.setState(this.stream ? 'connecting' : 'polling');
    this.stream?.reopen();
    void this.refreshAll();
  }

  private setState(s: ConnectionState): void {
    if (s === this.stateNow) return;
    this.stateNow = s;
    for (const l of [...this.stateListeners]) l(s);
  }
}
