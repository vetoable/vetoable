// The sandbox: a 5-scene story, then free play with "Try to break it".
import { useCallback, useEffect, useMemo, useReducer, useRef, useState } from 'react';
import { MOCK_ALLOWED, createApi, type SandboxApi } from './api';
import type { GoneReason } from './api/client';
import { guardWrites } from './api/gesture';
import { setPeople, setTransport } from './library/windows';
import { FreePlay } from './freeplay/FreePlay';
import type { BreakId } from './freeplay/breakit';
import { Simulation } from './freeplay/Simulation';
import { SandboxContext, clearOrderCache } from './state/context';
import { PartsContext } from './components/Parts';
import { useSandbox } from './state/sandbox';
import { Story } from './story/Story';
import { deriveTruth, initialView, loadMode, saveMode, viewReducer } from './story/machine';

export function App({ api: given }: { api?: SandboxApi } = {}) {
  const [api, setApi] = useState<SandboxApi | null>(given ?? null);
  const [expiredNote, setExpiredNote] = useState<GoneReason | null>(null);
  const cellSeen = useRef<(cellId: string) => void>(() => undefined);
  useEffect(() => {
    if (!given)
      void createApi({
        onExpired: setExpiredNote,
        onCell: (id) => cellSeen.current(id),
        // The people's tokens for the library's windows come with every session answer (start, recovery, reset).
        onSession: (session) => setPeople(session.cellId, session.tokens ?? {}),
      }).then(setApi);
  }, [given]);
  // The app only ever holds the guarded API: a write without a person's gesture rejects (api/gesture.ts, retro §9).
  const visitor = useMemo(() => {
    // Mock mode: the library's windows reach the same in-browser fake (no server behind /vetoable).
    if (api) setTransport(api.libraryTransport ? (p) => api.libraryTransport!(p) : null);
    return api ? guardWrites(api) : null;
  }, [api]);
  const { model, reset, reload, retryStart, reconnect, checkCell } = useSandbox(visitor);
  cellSeen.current = checkCell;

  const search = typeof location === 'undefined' ? '' : location.search;
  // ?scene links only in dev and test builds, and they only open views (README: the story's one source of truth).
  const [story, dispatch] = useReducer(viewReducer, undefined, () => initialView(search, MOCK_ALLOWED, loadMode()));
  const [freeStart, setFreeStart] = useState<BreakId | null>(null);
  const [intro, setIntro] = useState(false);
  const [showParts, setShowParts] = useState(false);
  const parts = useMemo(() => ({ show: showParts, story: story.mode === 'story', setShow: setShowParts }), [showParts, story.mode]);

  const doReset = useCallback(async () => {
    clearOrderCache();
    await reset();
  }, [reset]);

  // The tab's place in the story comes from the server state once it is read; afterwards only the visitor moves it.
  useEffect(() => {
    if (model.ready && story.mode === 'story' && story.cursor === null) dispatch({ type: 'place', truth: deriveTruth(model.data) });
  }, [model.ready, model.data, story.mode, story.cursor]);
  useEffect(() => saveMode(story.mode), [story.mode]);

  // Another tab replayed the story: the fresh sandbox's story starts here too, at scene 1, without typing (QA T3).
  const replays = useRef(model.replays);
  useEffect(() => {
    if (model.replays === replays.current) return;
    replays.current = model.replays;
    setIntro(false);
    setFreeStart(null);
    dispatch({ type: 'replay', byThisTab: false });
  }, [model.replays]);

  // The highlight is a story aid: free play starts without it.
  useEffect(() => {
    if (story.mode === 'free') setShowParts(false);
  }, [story.mode]);

  // Replay = a reset every open tab hears; this tab starts the story at scene 1 and may type the message.
  const restart = useCallback(async () => {
    clearOrderCache();
    // Two tabs pressing Replay at once share one new sandbox; the server says which one types the message (QA F1).
    const session = await reset({ replay: true });
    setFreeStart(null);
    dispatch({ type: 'replay', byThisTab: session?.typer !== false });
  }, [reset]);

  const ctx = useMemo(() => (visitor ? { api: visitor, data: model.data, reload } : null), [visitor, model.data, reload]);

  if (model.startError) {
    return (
      <main className="boot boot-error" role="alert">
        <h1>The sandbox didn’t start</h1>
        <p>{model.startError}</p>
        <button type="button" className="btn primary" onClick={retryStart}>
          Try again
        </button>
      </main>
    );
  }

  if (!ctx || !model.ready) {
    return (
      <div className="boot" aria-busy="true">
        <div className="skeleton tall" />
      </div>
    );
  }

  return (
    <SandboxContext.Provider value={ctx}>
      <PartsContext.Provider value={parts}>
      <div className={showParts ? 'parts-root parts-on' : 'parts-root'}>
      {model.connection === 'superseded' ? (
        <p className="banner" role="alert">
          A newer tab of this sandbox took over live updates (three tabs get them at a time), so this one is paused and may be out
          of date. Press “Use it here” to get them back in this tab.{' '}
          <button type="button" className="btn small inverse" onClick={() => void reconnect()}>
            Use it here
          </button>
        </p>
      ) : model.connection === 'failed' ? (
        <p className="banner" role="alert">
          Live updates stopped — the connection keeps failing.{' '}
          <button type="button" className="btn small inverse" onClick={() => void reconnect()}>
            Try again
          </button>
        </p>
      ) : (
        (model.connection === 'reconnecting' || model.expired || expiredNote) && (
          <p className="banner" role="status">
            {model.connection === 'reconnecting'
              ? 'Reconnecting…'
              : expiredNote === 'restarted' || (!expiredNote && model.restarted)
                ? 'The sandbox restarted — starting a fresh one.'
                : "Your sandbox ended after an hour without use — here's a fresh one."}
          </p>
        )
      )}
      {model.moved && (
        <p className="banner" role="status" data-testid="moved-notice">
          This tab moved to the sandbox another tab just started.
        </p>
      )}
      {/* A superseded tab is paused: nothing in it can be used until "Use it here" (QA M2). */}
      <div className="app-body" inert={model.connection === 'superseded'} aria-hidden={model.connection === 'superseded' || undefined}>
      {intro ? (
        <div className="intro">
          <Simulation
            onWithVetoable={() => {
              setIntro(false);
              setFreeStart('trick');
              dispatch({ type: 'skip' });
            }}
            onClose={() => setIntro(false)}
          />
        </div>
      ) : story.mode === 'story' ? (
        <Story view={story} dispatch={dispatch} onSimulation={() => setIntro(true)} onRestart={() => void restart()} />
      ) : (
        <FreePlay
          key={freeStart ?? 'free'}
          initial={freeStart}
          onReplay={restart}
          onReset={doReset}
        />
      )}
      </div>
      {api?.mode === 'mock' && <p className="mock-tag">mock data</p>}
      </div>
      </PartsContext.Provider>
    </SandboxContext.Provider>
  );
}
