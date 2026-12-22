// The client's insides, never handed out (review E4-1): the transport that sends requests and the cache that holds the
// server's answers. VetoableClient keeps one Core in a #private field; the windows and the gesture guard see only the
// client's methods and a frozen read-only view of the cache.
import { ChangeCache } from './cache.js';
import { DEFAULT_BASE_URL } from './endpoints.js';
import { Transport, type AuthConfig } from './http.js';
import type { EventSourceFactory } from './stream.js';

export interface ClientOptions {
  /** Default "/vetoable". */
  baseUrl?: string;
  /** Default "cookie". */
  auth?: AuthConfig;
  fetch?: typeof fetch;
  /** Tests pass a fake; by default EventSource (cookie) or a fetch reader (token). */
  eventSource?: EventSourceFactory;
  /** Polling period without a stream; default 30 s. */
  pollMs?: number;
  /** Re-read when the tab is shown again after this long; default 60 s. */
  staleAfterMs?: number;
  /**
   * A viewer (the read-only console): every change reads as nothing this person may do, so no window shows a write
   * button, and a write is refused before it is sent. A view, not a permission: what a person may do is decided by the
   * server's rights (ADR 0016 §20).
   */
  readOnly?: boolean;
}

const LIST_NOTIFY_MS = 250;

export class Core {
  readonly transport: Transport;
  readonly cache: ChangeCache;
  private readonly listListeners = new Set<() => void>();
  private readonly questionListeners = new Set<(changeSetId: string) => void>();
  private listTimer: ReturnType<typeof setTimeout> | null = null;

  constructor(readonly opts: ClientOptions) {
    this.transport = new Transport({
      baseUrl: opts.baseUrl ?? DEFAULT_BASE_URL,
      auth: opts.auth ?? 'cookie',
      fetch: opts.fetch,
    });
    this.cache = new ChangeCache(!!opts.readOnly);
  }

  onListsChanged(listener: () => void): () => void {
    this.listListeners.add(listener);
    return () => this.listListeners.delete(listener);
  }

  /** Someone asked about a change (the stream's 'question', no text): a window showing its thread re-reads it. */
  onQuestion(listener: (changeSetId: string) => void): () => void {
    this.questionListeners.add(listener);
    return () => this.questionListeners.delete(listener);
  }

  questionAsked(changeSetId: string): void {
    for (const l of [...this.questionListeners]) l(changeSetId);
  }

  /** Lists re-read their first page a moment later (debounced: a burst of events is one re-read). */
  listsMayHaveChanged(): void {
    if (this.listTimer) return;
    this.listTimer = setTimeout(() => {
      this.listTimer = null;
      for (const l of [...this.listListeners]) l();
    }, LIST_NOTIFY_MS);
  }

  stopTimers(): void {
    if (this.listTimer) clearTimeout(this.listTimer);
    this.listTimer = null;
  }
}
