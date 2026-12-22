import { afterEach, describe, expect, it, vi } from 'vitest';
import { EventStream, MAX_REOPENS, RECONNECT_NOTICE_MS, fetchEventSource, streamUrl, type EventSourceLike } from '../src/stream.js';
import type { StreamEvent } from '../src/shapes.js';

class FakeES implements EventSourceLike {
  readyState = 0;
  onopen: ((ev: Event) => unknown) | null = null;
  onerror: ((ev: Event) => unknown) | null = null;
  listeners = new Map<string, (ev: MessageEvent) => void>();
  constructor(readonly url: string) {}
  addEventListener(type: string, l: (ev: MessageEvent) => void) {
    this.listeners.set(type, l);
  }
  close() {
    this.readyState = 2;
  }
  emit(type: string, data: string, id = '') {
    this.listeners.get(type)?.(new MessageEvent(type, { data, lastEventId: id }));
  }
  fail() {
    this.readyState = 2;
    this.onerror?.(new Event('error'));
  }
}

function setup(lastId = 0) {
  const made: FakeES[] = [];
  const events: StreamEvent[] = [];
  const states: string[] = [];
  const ids: number[] = [];
  const s = new EventStream('/vetoable/events', { onEvent: (e) => events.push(e), onState: (x) => states.push(x) }, (u, last) => {
    ids.push(last);
    const es = new FakeES(u);
    made.push(es);
    return es;
  }, lastId);
  return { s, made, events, states, ids };
}

afterEach(() => vi.useRealTimers());

describe('EventStream', () => {
  it('resume url', () => {
    expect(streamUrl('/e', 0)).toBe('/e');
    expect(streamUrl('/e', 7)).toBe('/e?lastEventId=7');
    expect(streamUrl('/e?x=1', 7)).toBe('/e?x=1&lastEventId=7');
  });

  it('delivers change events once, in order of id, and ignores broken frames', () => {
    const { s, made, events } = setup();
    const es = made[0]!;
    es.emit('changeset', '{"changeSetId":"a","version":1}', '5');
    es.emit('changeset', '{"changeSetId":"a","version":1}', '5'); // duplicate after a reconnect
    es.emit('changeset', '{"changeSetId":"a","version":1}', '4'); // older
    es.emit('changeset', '{broken', '6');
    es.emit('ping', '', '');
    es.emit('run', '{"runId":"r"}');
    expect(events.map((e) => e.kind)).toEqual(['change', 'run']);
    expect(s.lastEventId).toBe(6);
  });

  it('ready, resync and a block with only an id move the cursor too; the reopen gets it', async () => {
    vi.useFakeTimers();
    const { s, made, events, ids } = setup();
    made[0]!.emit('ready', '{}', '40');
    made[0]!.emit('message', '', '45'); // id-only: entries this person may not see
    made[0]!.emit('resync', '{"reason":"too-far-behind"}', '47');
    expect(events.map((e) => e.kind)).toEqual(['ready', 'resync']);
    expect(s.lastEventId).toBe(47);
    made[0]!.fail();
    await vi.advanceTimersByTimeAsync(1000);
    expect(ids).toEqual([0, 47]);
    expect(made[1]!.url).toBe('/vetoable/events?lastEventId=47');
  });

  it('reopens with the last id after the reader gives up, with backoff; says reconnecting after 3 s; stops after the max', async () => {
    vi.useFakeTimers();
    const { made, states } = setup(3);
    expect(made[0]!.url).toBe('/vetoable/events?lastEventId=3');
    made[0]!.emit('changeset', '{"changeSetId":"a","version":1}', '9');
    made[0]!.fail();
    await vi.advanceTimersByTimeAsync(RECONNECT_NOTICE_MS);
    expect(states).toEqual(['reconnecting']);
    expect(made[1]!.url).toBe('/vetoable/events?lastEventId=9');
    made[1]!.onopen?.(new Event('open'));
    expect(states).toEqual(['reconnecting', 'open']);
    for (let i = 0; i <= MAX_REOPENS; i++) {
      made[made.length - 1]!.fail();
      await vi.advanceTimersByTimeAsync(10_000);
    }
    expect(states.at(-1)).toBe('stopped');
  });

  it('a transient error while the browser reconnects by itself is not a reopen', async () => {
    vi.useFakeTimers();
    const { made, states } = setup();
    made[0]!.readyState = 0;
    made[0]!.onerror?.(new Event('error'));
    made[0]!.emit('changeset', '{"changeSetId":"a","version":1}', '1');
    await vi.advanceTimersByTimeAsync(RECONNECT_NOTICE_MS + 10);
    expect(made).toHaveLength(1);
    expect(states).toEqual([]);
  });

  it('evicted stops; reopen starts again; close is final', () => {
    const { s, made, states, events } = setup();
    made[0]!.emit('evicted', '');
    expect(states).toEqual(['stopped']);
    expect(s.isClosed).toBe(true);
    s.reopen();
    expect(made).toHaveLength(2);
    s.close();
    made[1]!.emit('changeset', '{"changeSetId":"a","version":1}', '1');
    expect(events).toEqual([]);
  });
});

describe('fetchEventSource (token sign-in)', () => {
  const sse = (chunks: string[], status = 200) =>
    (async () =>
      new Response(
        new ReadableStream({
          start(c) {
            for (const ch of chunks) c.enqueue(new TextEncoder().encode(ch));
            c.close();
          },
        }),
        { status, headers: { 'Content-Type': 'text/event-stream' } },
      )) as unknown as typeof fetch;

  it('reads frames split across chunks, with ids and comments, then reports the end as CLOSED', async () => {
    const got: string[] = [];
    let auth = '';
    const f = (async (u: RequestInfo | URL, init: RequestInit = {}) => {
      auth = new Headers(init.headers).get('Authorization') ?? '';
      return sse([': ping\n\n', 'event: changeset\nid: 4\ndata: {"changeSetId"', ':"a","version":2}\n\n', 'id: 9\n\n', 'event: resync\ndata:\r\n\r\n'])(u, init);
    }) as typeof fetch;
    const es = fetchEventSource('/e', async () => ({ Authorization: 'Bearer x' }), f);
    const opened = vi.fn();
    es.onopen = opened;
    es.addEventListener('changeset', (e) => got.push(`changeset ${e.lastEventId} ${e.data}`));
    es.addEventListener('message', (e) => got.push(`id-only ${e.lastEventId}`));
    es.addEventListener('resync', () => got.push('resync'));
    const closed = new Promise<void>((r) => (es.onerror = () => r()));
    await closed;
    expect(auth).toBe('Bearer x');
    expect(opened).toHaveBeenCalled();
    expect(got).toEqual(['changeset 4 {"changeSetId":"a","version":2}', 'id-only 9', 'resync']);
    expect(es.readyState).toBe(2);
  });

  it('silence longer than the ping interval is a dead link: CLOSED', async () => {
    const hang = (async () =>
      new Response(new ReadableStream({ start: (c) => c.enqueue(new TextEncoder().encode(': ping\n\n')) }), { status: 200 })) as unknown as typeof fetch;
    const es = fetchEventSource('/e', async () => ({}), hang, 50);
    const t0 = Date.now();
    await new Promise<void>((r) => (es.onerror = () => r()));
    expect(Date.now() - t0).toBeGreaterThanOrEqual(45);
    expect(es.readyState).toBe(2);
  });

  it('a refused stream is CLOSED at once; close() aborts quietly', async () => {
    const es = fetchEventSource('/e', async () => ({}), sse([], 404));
    await new Promise<void>((r) => (es.onerror = () => r()));
    expect(es.readyState).toBe(2);
    const quiet = fetchEventSource('/e', async () => ({}), (() => new Promise(() => undefined)) as typeof fetch);
    const err = vi.fn();
    quiet.onerror = err;
    quiet.close();
    expect(err).not.toHaveBeenCalled();
  });
});
