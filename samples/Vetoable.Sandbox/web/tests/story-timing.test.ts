import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { MockSandboxApi } from '../src/api/mock';
import type { FeedItem, StreamEvent } from '../src/api/types';
import { STORY_COMPLAINT, STORY_SEND_AT } from '../src/copy';

describe('the story first answer', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('is on screen within 7 s of the shop, with at least half a second to spare (the 7 s is a claim, not a test budget)', async () => {
    const api = new MockSandboxApi(); // the mock's own latency and timeline, as the story runs them
    const events: StreamEvent[] = [];
    api.openStream({ onEvent: (e) => events.push(e), onResync: () => {}, onConnection: () => {} }, 0);
    const replied = () => events.some((e) => e.type === 'feed' && (e.data as FeedItem).kind === 'agentStep' && ((e.data as { lane: string }).lane ?? '').startsWith('customer-chat:'));
    const sent = api.chat(10249, STORY_COMPLAINT); // sent at STORY_SEND_AT
    await vi.advanceTimersByTimeAsync(120); // the mock's latency
    await sent;
    let waited = 0;
    while (!replied() && waited < 10_000) { await vi.advanceTimersByTimeAsync(50); waited += 50; }
    expect(replied()).toBe(true);
    // From the shop being on screen: the typing, the mock's latency (120 ms, spent inside api.chat above) and the assistant's own run.
    const total = STORY_SEND_AT + 120 + waited; // the run's timers start when the message is accepted
    expect(total).toBeLessThanOrEqual(6100); // the page adds about 0.35 s of its own before the story starts: 7000 - 350 - 6100 leaves 0.5 s
  });
});
