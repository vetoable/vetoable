import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { MAX_REOPENS, RECONNECT_NOTICE_MS, SandboxStream, TAB_ID, type EventSourceLike } from '../src/api/stream';
import type { StreamEvent } from '../src/api/types';

class FakeEventSource implements EventSourceLike {
  static all: FakeEventSource[] = [];
  readyState = 0;
  onopen: ((ev: Event) => unknown) | null = null;
  onerror: ((ev: Event) => unknown) | null = null;
  closed = false;
  private listeners = new Map<string, ((ev: MessageEvent) => void)[]>();
  constructor(readonly url: string) {
    FakeEventSource.all.push(this);
  }
  addEventListener(type: string, l: (ev: MessageEvent) => void) {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), l]);
  }
  close() {
    this.closed = true;
    this.readyState = 2;
  }
  open() {
    this.readyState = 1;
    this.onopen?.(new Event('open'));
  }
  send(type: string, id: number | '', data: unknown) {
    const ev = new MessageEvent(type, { data: JSON.stringify(data), lastEventId: String(id) });
    for (const l of this.listeners.get(type) ?? []) l(ev);
  }
  /** Browser keeps retrying by itself (readyState CONNECTING). */
  drop() {
    this.readyState = 0;
    this.onerror?.(new Event('error'));
  }
  /** Browser gave up (e.g. HTTP 502). */
  fail() {
    this.readyState = 2;
    this.onerror?.(new Event('error'));
  }
}

const order = (id: number, refunded = 0) => ({ id, customer: 'Alfreds Futterkiste', customerId: 1, total: 1284.6, refunded, status: 'Shipped' });

function setup(lastId = 0) {
  const events: StreamEvent[] = [];
  const onResync = vi.fn();
  const onConnection = vi.fn();
  const stream = new SandboxStream({ onEvent: (e) => events.push(e), onResync, onConnection }, lastId, (u) => new FakeEventSource(u), '');
  return { events, onResync, onConnection, stream, es: () => FakeEventSource.all[FakeEventSource.all.length - 1]! };
}

describe('SandboxStream (SSE resume)', () => {
  beforeEach(() => {
    FakeEventSource.all = [];
    vi.useFakeTimers();
  });
  afterEach(() => vi.useRealTimers());

  it('opens /sandbox/stream, resuming from the snapshot id via query', () => {
    setup(42);
    expect(FakeEventSource.all[0]!.url).toBe(`/sandbox/stream?tab=${TAB_ID}&lastEventId=42`); // one tab = one slot on the server
  });

  it('carries lastEventId=0 too: a reconnect before the first event still resumes from the snapshot (CI 15.12)', () => {
    // The browser reconnects by itself to the same URL and sends Last-Event-ID only after an event with an id arrived.
    // Without the cursor in the URL the server would start "from now" and the events of the gap would be lost.
    const t = setup(0);
    expect(t.es().url).toBe(`/sandbox/stream?tab=${TAB_ID}&lastEventId=0`);
    t.es().open();
    t.es().drop(); // down before any event: the browser retries the same URL
    expect(FakeEventSource.all).toHaveLength(1);
    t.es().fail(); // or gives up: our reopen carries the cursor as well
    vi.advanceTimersByTime(1000);
    expect(t.es().url).toBe(`/sandbox/stream?tab=${TAB_ID}&lastEventId=0`);
  });

  it('names the cell its cursor belongs to, so another cell answers a resync instead of skipping events', () => {
    new SandboxStream({ onEvent: () => undefined, onResync: () => undefined, onConnection: () => undefined }, 5, (u) => new FakeEventSource(u), '', 'c1');
    expect(FakeEventSource.all[0]!.url).toBe(`/sandbox/stream?tab=${TAB_ID}&cell=c1&lastEventId=5`);
  });

  it('parses typed events and tracks the last id', () => {
    const t = setup();
    t.es().open();
    t.es().send('order', 1, order(10248, 48.9));
    t.es().send('changeset', 2, { specversion: '1.0', type: 'vetoable.changeset', data: { id: 'cs-1', status: 'Pending' } });
    expect(t.events.map((e) => e.type)).toEqual(['order', 'changeset']);
    expect((t.events[0]!.data as { refunded: number }).refunded).toBe(48.9);
    expect((t.events[1]!.data as { status: string }).status).toBe('waiting');
    expect(t.stream.lastEventId).toBe(2);
  });

  it('drops duplicates after the browser reconnects with Last-Event-ID', () => {
    const t = setup();
    t.es().open();
    t.es().send('order', 1, order(10248));
    t.es().send('order', 2, order(10248));
    t.es().drop();
    t.es().open();
    t.es().send('order', 2, order(10248)); // server replays from its own idea of the id
    t.es().send('order', 3, order(10248));
    expect(t.events.map((e) => e.id)).toEqual([1, 2, 3]);
    expect(FakeEventSource.all).toHaveLength(1); // browser handled it, no new EventSource
  });

  it('when the browser gives up, opens a new EventSource with ?lastEventId after backoff', () => {
    const t = setup();
    t.es().open();
    t.es().send('feed', 7, { kind: 'complaint', id: 'c1', orderId: 10248, amount: 48.9, text: 'x' });
    const first = t.es();
    first.fail();
    expect(first.closed).toBe(true);
    expect(FakeEventSource.all).toHaveLength(1);
    vi.advanceTimersByTime(1000);
    expect(FakeEventSource.all).toHaveLength(2);
    expect(t.es().url).toBe(`/sandbox/stream?tab=${TAB_ID}&lastEventId=7`);
    t.es().fail();
    vi.advanceTimersByTime(1999);
    expect(FakeEventSource.all).toHaveLength(2); // second backoff is 2 s
    vi.advanceTimersByTime(1);
    expect(FakeEventSource.all).toHaveLength(3);
  });

  it('reports "reconnecting" only after 3 s down, and "open" once back', () => {
    const t = setup();
    t.es().open();
    t.es().drop();
    vi.advanceTimersByTime(RECONNECT_NOTICE_MS - 1);
    expect(t.onConnection).not.toHaveBeenCalled();
    t.es().open(); // back within 3 s: nothing shown at all
    vi.advanceTimersByTime(5000);
    expect(t.onConnection).not.toHaveBeenCalled();
    t.es().drop();
    vi.advanceTimersByTime(RECONNECT_NOTICE_MS);
    expect(t.onConnection).toHaveBeenLastCalledWith('reconnecting');
    t.es().open();
    expect(t.onConnection).toHaveBeenLastCalledWith('open');
    expect(t.onConnection).toHaveBeenCalledTimes(2);
  });

  it('resync asks the app to re-read state; resumeFrom moves the cursor', () => {
    const t = setup();
    t.es().open();
    t.es().send('resync', 100, null);
    expect(t.onResync).toHaveBeenCalledTimes(1);
    t.stream.resumeFrom(120);
    t.es().send('order', 110, order(10248));
    t.es().send('order', 121, order(10248));
    expect(t.events.map((e) => e.id)).toEqual([121]);
  });

  it('a malformed event is ignored, close() stops reconnects', () => {
    const t = setup();
    t.es().open();
    const ev = new MessageEvent('order', { data: '{not json', lastEventId: '1' });
    expect(() => (t.es() as unknown as { listeners: Map<string, ((e: MessageEvent) => void)[]> }).listeners.get('order')![0]!(ev)).not.toThrow();
    expect(t.events).toHaveLength(0);
    t.stream.close();
    t.es().fail();
    vi.advanceTimersByTime(20000);
    expect(FakeEventSource.all).toHaveLength(1);
  });
});

describe('SandboxStream – limits of retrying (review 1.1)', () => {
  beforeEach(() => {
    FakeEventSource.all = [];
    vi.useFakeTimers();
  });
  afterEach(() => vi.useRealTimers());

  it('gives up after MAX_REOPENS failed opens in a row, says "failed", and can be reopened', () => {
    const t = setup();
    for (let i = 0; i <= MAX_REOPENS; i++) {
      t.es().fail();
      vi.advanceTimersByTime(10000);
    }
    expect(t.onConnection).toHaveBeenLastCalledWith('failed');
    const opened = FakeEventSource.all.length;
    vi.advanceTimersByTime(60000);
    expect(FakeEventSource.all.length).toBe(opened); // no blind retrying forever
    t.stream.reopen();
    expect(FakeEventSource.all.length).toBe(opened + 1);
  });

  it('a "superseded" cell event stops this tab without a retry or a reload', () => {
    const t = setup();
    t.es().open();
    t.es().send('order', 5, order(10248));
    // EventSource repeats the last id on a frame without one: it must not be taken for a duplicate.
    t.es().send('cell', 5, { reason: 'superseded' });
    expect(t.onConnection).toHaveBeenLastCalledWith('superseded');
    expect(t.events).toHaveLength(1);
    expect(t.es().closed).toBe(true);
    vi.advanceTimersByTime(60000);
    expect(FakeEventSource.all).toHaveLength(1);
  });
});
