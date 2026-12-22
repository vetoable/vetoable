import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { SandboxApi, SandboxState, StreamHandlers } from '../src/api/types';
import { emptyState, REREAD_BACKOFF_MS, useSandbox } from '../src/state/sandbox';

// CI 15.12 (tabs.spec.ts, the race of another tab's Reset): this tab's one re-read after the "cell" event failed (a network
// blip; locally an aborted request) and nothing tried again, so the tab stayed on the dead sandbox. The re-read now retries
// with backoff, never leaves an unhandled rejection, and moves the tab when the server is on another cell.

const state = (cellId: string, lastEventId = 0): SandboxState => ({ ...emptyState, cellId, lastEventId });

function fakeApi(getState: () => Promise<SandboxState>) {
  const opened: { handlers: StreamHandlers; lastEventId: number; cellId?: string }[] = [];
  const api = {
    createSession: vi.fn(async () => ({ expired: false })),
    getState: vi.fn(getState),
    reset: vi.fn(),
    openStream: vi.fn((handlers: StreamHandlers, lastEventId: number, cellId?: string) => {
      opened.push({ handlers, lastEventId, cellId });
      return { close: vi.fn(), reopen: vi.fn(), resumeFrom: vi.fn(), lastEventId };
    }),
  } as unknown as SandboxApi;
  return { api, opened };
}

const anotherTabsReset = { type: 'cell', id: 3, data: { reason: 'reset' } } as const;

describe('useSandbox: the re-read after another tab’s Reset', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('one failed getState is tried again; the tab then moves to the new cell and streams from it', async () => {
    const answers: (() => Promise<SandboxState>)[] = [
      async () => state('old', 2), // start
      async () => Promise.reject(new TypeError('Failed to fetch')), // the blip right after the other tab's Reset
      async () => state('new', 0),
      async () => state('new', 0), // the connect that the move starts
    ];
    const { api, opened } = fakeApi(() => (answers.shift() ?? (async () => state('new', 0)))());
    // An unhandled rejection (the old `void load()`) fails this run by itself: Vitest reports it as an error.
    const { result } = renderHook(() => useSandbox(api));
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(result.current.model.data.cellId).toBe('old');
    expect(opened[0]).toMatchObject({ lastEventId: 2, cellId: 'old' });

    await act(async () => {
      opened[0]!.handlers.onEvent(anotherTabsReset);
      await vi.advanceTimersByTimeAsync(REREAD_BACKOFF_MS[0]!);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });

    expect(result.current.model.data.cellId).toBe('new');
    expect(result.current.model.moved).toBe(true);
    expect(result.current.model.connection).not.toBe('failed');
    expect(opened.at(-1)).toMatchObject({ lastEventId: 0, cellId: 'new' });
  });

  it('a re-read that keeps failing ends in "failed" (the banner with Try again), never silently on the old cell', async () => {
    let first = true;
    const { api, opened } = fakeApi(async () => {
      if (first) {
        first = false;
        return state('old', 2);
      }
      throw new TypeError('Failed to fetch');
    });
    const errors = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { result } = renderHook(() => useSandbox(api));
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    await act(async () => {
      opened[0]!.handlers.onEvent(anotherTabsReset);
      await vi.advanceTimersByTimeAsync(REREAD_BACKOFF_MS.reduce((a, b) => a + b, 0));
    });
    expect(api.getState).toHaveBeenCalledTimes(1 + REREAD_BACKOFF_MS.length + 1);
    expect(result.current.model.connection).toBe('failed');
    expect(errors).toHaveBeenCalledWith('[sandbox] re-read failed', expect.any(TypeError));
    errors.mockRestore();
  });

  it('a resync re-reads the same way', async () => {
    const answers = [async () => state('a', 1), async () => Promise.reject(new TypeError('x')), async () => state('a', 9)];
    const { api, opened } = fakeApi(() => (answers.shift() ?? (async () => state('a', 9)))());
    const { result } = renderHook(() => useSandbox(api));
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    await act(async () => {
      opened[0]!.handlers.onResync();
      await vi.advanceTimersByTimeAsync(REREAD_BACKOFF_MS[0]!);
    });
    expect(result.current.model.data.lastEventId).toBe(9);
    expect(result.current.model.moved).toBe(false);
  });

  it('unmounted while a re-read sleeps in its backoff: no more reads and no orphan stream that would take the slot', async () => {
    const answers = [async () => state('old', 2), async () => Promise.reject(new TypeError('blip'))];
    const { api, opened } = fakeApi(() => (answers.shift() ?? (async () => state('new', 0)))());
    const { unmount } = renderHook(() => useSandbox(api));
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    await act(async () => {
      opened[0]!.handlers.onEvent(anotherTabsReset);
      await vi.advanceTimersByTimeAsync(0); // the first try fails; the loop sleeps
    });
    const reads = vi.mocked(api.getState).mock.calls.length;
    unmount();
    await act(async () => {
      await vi.advanceTimersByTimeAsync(REREAD_BACKOFF_MS.reduce((a, b) => a + b, 0));
    });
    expect(vi.mocked(api.getState).mock.calls.length).toBe(reads);
    expect(opened).toHaveLength(1);
  });

  it('"failed" stays while the old stream says "open"; a re-read that lands clears it', async () => {
    let failing = false;
    const { api, opened } = fakeApi(async () => {
      if (failing) throw new TypeError('down');
      return state('a', 1);
    });
    const errors = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { result } = renderHook(() => useSandbox(api));
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    failing = true;
    await act(async () => {
      opened[0]!.handlers.onResync();
      await vi.advanceTimersByTimeAsync(REREAD_BACKOFF_MS.reduce((a, b) => a + b, 0));
    });
    expect(result.current.model.connection).toBe('failed');
    act(() => opened[0]!.handlers.onConnection('open'));
    expect(result.current.model.connection).toBe('failed');
    failing = false;
    await act(async () => {
      opened[0]!.handlers.onResync();
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(result.current.model.connection).toBe('open');
    act(() => opened[0]!.handlers.onConnection('reconnecting'));
    expect(result.current.model.connection).toBe('reconnecting');
    errors.mockRestore();
  });
});
