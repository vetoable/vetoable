// Sandbox data on the client: a snapshot from GET /sandbox/state, then
// stream events applied on top. Pure reducer + one hook (useSandbox).
import { useCallback, useEffect, useReducer, useRef, useState } from 'react';
import { ApiError } from '../api/client';
import type { ConnectionState, SandboxApi, SandboxState, StreamEvent, StreamHandle } from '../api/types';

export interface SandboxModel {
  ready: boolean;
  data: SandboxState;
  connection: ConnectionState;
  expired: boolean;
  /** The old session was gone because the host restarted, not because it ended (QA M3). */
  restarted: boolean;
  /** The sandbox could not start: the line to show, with a "Try again" button. */
  startError: string | null;
  /** This tab found the server on another cell (another tab reset it) and moved to it: say so (QA F2). */
  moved: boolean;
  /** Grows when another tab replayed the story (its reset said "replay"): this tab starts the story too (QA T3). */
  replays: number;
}

export type SandboxAction =
  | { type: 'snapshot'; state: SandboxState }
  /** The changes as the server reads them now (outOfDate, now values); nothing else of the snapshot is taken. */
  | { type: 'cards'; changesets: SandboxState['changesets'] }
  | { type: 'event'; event: StreamEvent }
  | { type: 'connection'; state: ConnectionState }
  | { type: 'expired'; restarted?: boolean }
  | { type: 'replayed' }
  | { type: 'moved' }
  | { type: 'startError'; message: string | null };

export const emptyState: SandboxState = { cellId: '', orders: [], changesets: [], feed: [], history: [], lastEventId: 0 };
export const initialModel: SandboxModel = { ready: false, data: emptyState, connection: 'connecting', expired: false, startError: null, replays: 0, restarted: false, moved: false };

function upsert<T extends { id: string | number }>(list: T[], item: T): T[] {
  const i = list.findIndex((x) => x.id === item.id);
  if (i < 0) return [...list, item];
  const next = list.slice();
  next[i] = item;
  return next;
}

export function sandboxReducer(m: SandboxModel, a: SandboxAction): SandboxModel {
  switch (a.type) {
    case 'snapshot':
      return { ...m, ready: true, data: a.state };
    case 'cards': {
      // A card the stream moved meanwhile (a higher version) is kept; the rest take what the server says now.
      let list = m.data.changesets;
      for (const c of a.changesets) {
        const have = list.find((x) => x.id === c.id);
        if (!have || have.version <= c.version) list = upsert(list, c);
      }
      return { ...m, data: { ...m.data, changesets: list } };
    }
    case 'connection':
      return { ...m, connection: a.state };
    case 'expired':
      return { ...m, expired: true, restarted: !!a.restarted };
    case 'replayed':
      return { ...m, replays: m.replays + 1 };
    case 'moved':
      return { ...m, moved: true };
    case 'startError':
      return { ...m, startError: a.message };
    case 'event': {
      const e = a.event;
      const d = { ...m.data, lastEventId: Math.max(m.data.lastEventId, e.id) };
      switch (e.type) {
        case 'feed':
          d.feed = upsert(d.feed, e.data);
          break;
        case 'changeset':
          d.changesets = upsert(d.changesets, e.data);
          break;
        case 'order':
          d.orders = upsert(d.orders, e.data);
          break;
        case 'history':
          d.history = upsert(d.history, e.data);
          break;
        default:
          return m;
      }
      return { ...m, data: d };
    }
  }
}

/** Waits between the tries of a re-read that failed (a blip, an aborted request): about 7 s in all. */
export const REREAD_BACKOFF_MS = [250, 500, 1000, 2000, 4000];

/** Session → snapshot → stream. Re-reads state on resync, reset and expiry. */
export function useSandbox(api: SandboxApi | null) {
  const [model, dispatch] = useReducer(sandboxReducer, initialModel);
  const streamRef = useRef<StreamHandle | null>(null);
  const [attempt, setAttempt] = useState(0);

  const load = useCallback(async () => {
    if (!api) return;
    const state = await api.getState();
    dispatch({ type: 'snapshot', state });
    streamRef.current?.resumeFrom(state.lastEventId);
    return state;
  }, [api]);

  // Set below (checkCell needs connect, connect needs this): the re-read moves the tab when the server is on another cell.
  const checkCellRef = useRef<(cellId: string) => void>(() => undefined);

  // This hook's life: the start effect's cleanup (unmount, or "Try again" starting afresh) moves it on, and anything begun
  // before - a re-read sleeping in its backoff, a connect waiting for its read - stops there instead of opening an orphan
  // stream that would take this tab's slot on the server. A counter, not a flag: after "Try again" the new start must not
  // revive the old start's loops.
  const life = useRef(0);

  // A re-read that gave up said "failed"; that stays until a read lands. The old stream coming back ("open") on the old
  // cell must not hide it, or the tab would sit on the dead sandbox without the banner.
  const rereadFailed = useRef(false);
  const onConnection = useCallback((s: ConnectionState) => {
    if (rereadFailed.current && s !== 'failed') return;
    dispatch({ type: 'connection', state: s });
  }, []);

  /**
   * The re-read after a "cell" event (another tab's Reset, an expiry) or a resync. It must land: one failed or aborted
   * getState would leave this tab on a dead cell (CI 15.12: a network blip right after another tab's Reset). So a few tries
   * with backoff, never an unhandled rejection; then the tab moves if the server is on another cell. Still failing: the
   * stream says "failed" and the banner offers "Try again" - no tab sits on the old sandbox without saying so.
   */
  const reread = useCallback(async () => {
    const mine = life.current;
    for (let attempt = 0; ; attempt++) {
      if (life.current !== mine) return;
      try {
        const state = await load();
        if (life.current !== mine) return;
        if (rereadFailed.current) {
          rereadFailed.current = false;
          dispatch({ type: 'connection', state: 'open' });
        }
        // load() dispatched the snapshot, but React renders it later: shown.current still holds the cell this tab showed,
        // so checkCell sees the old one and moves the tab (the client's X-Sandbox-Cell hook may have done so already; then
        // shown.current is the new cell and this is a no-op).
        if (state) checkCellRef.current(state.cellId);
        return;
      } catch (e) {
        if (life.current !== mine) return;
        if (attempt >= REREAD_BACKOFF_MS.length) {
          console.error('[sandbox] re-read failed', e);
          rereadFailed.current = true;
          dispatch({ type: 'connection', state: 'failed' });
          return;
        }
        await new Promise((r) => setTimeout(r, REREAD_BACKOFF_MS[attempt]));
      }
    }
  }, [load]);

  // One live stream per tab, always: overlapping connects (a re-sync while a reset's connect is still reading - a slow
  // phone after Replay) each close what is open, and only the newest one opens a stream (CI flake under throttling).
  const generation = useRef(0);
  const connect = useCallback(async () => {
    if (!api) return;
    const mine = ++generation.current;
    const alive = life.current;
    streamRef.current?.close();
    streamRef.current = null;
    const state = await load();
    if (mine !== generation.current) return; // a newer connect took over
    if (alive !== life.current) return; // unmounted or started afresh meanwhile: no orphan stream
    rereadFailed.current = false;
    (streamRef.current as StreamHandle | null)?.close();
    streamRef.current = api.openStream(
      {
        onEvent: (event) => {
          if (event.type === 'cell') {
            // Our own reset: its answer already carries the new cookie and connect() follows; re-reading now would use the
            // old one (QA B1). Any other tab's reset or an expiry: re-read.
            if (!resetting.current) {
              if (event.data.reason === 'replay') dispatch({ type: 'replayed' });
              void reread();
            }
            return;
          }
          dispatch({ type: 'event', event });
          // An order moved: a waiting change that writes it may be out of date now; the server says so when read (QA N2).
          // Only the cards are taken from that read, so no stream event that arrives meanwhile is lost.
          if (event.type === 'order')
            void api.getState().then((s) => dispatch({ type: 'cards', changesets: s.changesets }), () => undefined);
        },
        onResync: () => void reread(),
        onConnection,
      },
      state?.lastEventId ?? 0,
      state?.cellId,
    );
  }, [api, load, reread, onConnection]);

  useEffect(() => {
    if (!api) return;
    let cancelled = false;
    dispatch({ type: 'startError', message: null });
    (async () => {
      const session = await api.createSession();
      if (cancelled) return;
      if (session.expired) dispatch({ type: 'expired', restarted: session.restarted });
      await connect();
    })().catch((e: unknown) => {
      if (cancelled) return;
      console.error('[sandbox] start failed', e);
      dispatch({ type: 'startError', message: e instanceof ApiError ? e.display : 'The sandbox could not start — check your connection.' });
    });
    return () => {
      cancelled = true;
      life.current++;
      streamRef.current?.close();
      streamRef.current = null;
    };
  }, [api, connect, attempt]);

  /** "Try again" after a failed start. */
  const retryStart = useCallback(() => setAttempt((n) => n + 1), []);

  /** Live updates again (after "failed", or "use it here" after another tab took over): re-read, then reopen. */
  const reconnect = useCallback(async () => {
    dispatch({ type: 'connection', state: 'connecting' });
    try {
      const state = await load(); // a dead cookie (401/410) gets a fresh session inside the client (QA M3)
      rereadFailed.current = false;
      if (state) streamRef.current?.resumeFrom(state.lastEventId);
      streamRef.current?.reopen();
    } catch (e) {
      console.error('[sandbox] reconnect failed', e);
      dispatch({ type: 'connection', state: 'failed' }); // the banner and its button stay: no dead page
    }
  }, [load]);

  const resetting = useRef(false);
  // The server answered from another cell than the one this tab shows (another tab reset the sandbox): move to it, visibly,
  // never keep showing the old one (QA F2). Checked on every answer's X-Sandbox-Cell and when the tab gets focus again.
  const shown = useRef('');
  shown.current = model.data.cellId;
  const checkCell = useCallback(
    (cellId: string) => {
      if (!cellId || resetting.current || !shown.current || cellId === shown.current) return;
      shown.current = cellId;
      dispatch({ type: 'moved' });
      void connect();
    },
    [connect],
  );
  checkCellRef.current = checkCell;
  useEffect(() => {
    if (!api) return;
    // Only once this tab has its sandbox: an early read (a focus while starting) could race the start's session.
    const look = () => void (shown.current ? api.getState().then((s) => checkCell(s.cellId), () => undefined) : undefined);
    const onVisible = () => document.visibilityState === 'visible' && look();
    window.addEventListener('focus', look);
    document.addEventListener('visibilitychange', onVisible);
    return () => {
      window.removeEventListener('focus', look);
      document.removeEventListener('visibilitychange', onVisible);
    };
  }, [api, checkCell]);

  const reset = useCallback(async (opts: { replay?: boolean } = {}) => {
    if (!api) return;
    resetting.current = true;
    try {
      const session = await api.reset(opts);
      await connect();
      return session;
    } finally {
      resetting.current = false;
    }
  }, [api, connect]);

  return { model, reload: load, reset, retryStart, reconnect, checkCell, markExpired: () => dispatch({ type: 'expired' }) };
}
