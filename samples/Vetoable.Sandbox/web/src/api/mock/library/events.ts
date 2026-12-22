// GET /vetoable/events in the mock (design §7, ADR 0017): 'ready' first (id = where the stream starts), then a 'changeset'
// {type, changeSetId, version} per transition of a card - nothing that depends on the person, the client re-reads - a
// 'run' {runId} when the assistant's run for this person moves, and 'resync' when the sandbox starts over. Ids are the
// store's event seq, so a resume (Last-Event-ID / ?lastEventId) replays what was missed from the store's log.
import type { EventSourceFactory, EventSourceLike } from '@vetoable/client';
import type { StreamEvent } from '../../types';
import type { MockStore } from '../store';
import { RIGHTS, type Person } from './http';
import { runIdOf, seesRuns } from './runs';

export interface Frame {
  name: 'ready' | 'changeset' | 'run' | 'resync';
  id: number | null;
  data: string;
}

const TYPES: Record<string, string> = {
  Applied: 'applied',
  Rejected: 'rejected',
  Withdrawn: 'withdrawn',
  Stale: 'stale',
  Failed: 'failed',
  Reverted: 'reverted',
  Approved: 'approved',
};

function frameOf(st: MockStore, me: Person, e: StreamEvent): Frame | null {
  if (e.type === 'changeset') {
    const card = st.cards.get(e.data.id);
    if (!card) return null;
    const status = String(card.libraryStatus);
    const type = TYPES[status] ?? ((card.approvals as unknown[]).length > 0 ? 'approval_added' : 'proposed');
    return { name: 'changeset', id: e.id, data: JSON.stringify({ type: `vetoable.changeset.${type}`, changeSetId: card.id, version: card.version }) };
  }
  if (e.type === 'feed' && e.data.kind === 'agentStep' && e.data.complaintId && seesRuns(me, RIGHTS[me].viewAgentRuns))
    return { name: 'run', id: null, data: JSON.stringify({ runId: runIdOf(st, Number(e.data.complaintId)) }) };
  if (e.type === 'cell' || e.type === 'resync') return { name: 'resync', id: null, data: JSON.stringify({ reason: 'unknown-cursor' }) };
  return null;
}

/** Frames from `from` on (0: from now), 'ready' first; returns the unsubscribe. */
export function subscribe(st: MockStore, me: Person, from: number, push: (f: Frame) => void): () => void {
  const start = from > 0 ? from : st.seq;
  push({ name: 'ready', id: start, data: '{}' });
  const handle = st.openStream(
    {
      onEvent: (e) => {
        const f = frameOf(st, me, e);
        if (f) push(f);
      },
      onResync: () => push({ name: 'resync', id: null, data: JSON.stringify({ reason: 'unknown-cursor' }) }),
      onConnection: () => {},
    },
    start,
  );
  return () => handle.close();
}

/** One SSE frame as text. */
export function sse(f: Frame): string {
  return `event: ${f.name}\n${f.id != null ? `id: ${f.id}\n` : ''}data: ${f.data}\n\n`;
}

const PING_MS = 15_000;

/** The stream as fetch answers it (token sign-in reads /events with fetch): text/event-stream until aborted. */
export function eventsResponse(st: MockStore, me: Person, from: number, signal: AbortSignal | null): Response {
  const enc = new TextEncoder();
  let stop = () => {};
  const body = new ReadableStream<Uint8Array>({
    start(controller) {
      let open = true;
      const send = (s: string) => {
        if (open) controller.enqueue(enc.encode(s));
      };
      const off = subscribe(st, me, from, (f) => send(sse(f)));
      const ping = setInterval(() => send(': ping\n\n'), PING_MS);
      stop = () => {
        if (!open) return;
        open = false;
        off();
        clearInterval(ping);
        try {
          controller.close();
        } catch {
          /* already closed */
        }
      };
      signal?.addEventListener('abort', () => stop());
    },
    cancel() {
      stop();
    },
  });
  return new Response(body, { status: 200, headers: { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-cache' } });
}

const CLOSED = 2;

/** An EventSourceFactory for the client: the same frames, delivered as MessageEvents. */
export function eventSource(st: MockStore, me: Person): EventSourceFactory {
  return (_url, lastEventId) => {
    const listeners = new Map<string, Set<(ev: MessageEvent) => void>>();
    let off: (() => void) | null = null;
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
        off?.();
        off = null;
      },
    };
    // EventStream sets onopen and its listeners right after the factory returns: open on the next tick.
    queueMicrotask(() => {
      if (src.readyState === CLOSED) return;
      src.readyState = 1;
      src.onopen?.(new Event('open'));
      off = subscribe(st, me, lastEventId, (f) => {
        if (src.readyState === CLOSED) return;
        const ev = new MessageEvent(f.name, { data: f.data, lastEventId: f.id == null ? '' : String(f.id) });
        for (const l of [...(listeners.get(f.name) ?? [])]) l(ev);
      });
    });
    return src;
  };
}
