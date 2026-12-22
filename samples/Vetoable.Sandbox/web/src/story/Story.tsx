// The story frame: progress, one caption, one window, Back / Next, Skip.
import { withGesture } from '../api/gesture';
import { useCallback, useEffect, useRef, useState, type Dispatch } from 'react';
import { Setup } from './Setup';
import { Logo, Wordmark } from '../components/Logo';
import { STORY_COMPLAINT, STORY_ORDER, STORY_SEND_AT, STORY_TYPE_AT } from '../copy';
import { useOrder, useSandboxCtx } from '../state/context';
import { ApprovalWindow } from '../windows/ApprovalWindow';
import { BackOffice, type Section } from '../windows/BackOffice';
import { PersonRoot, RecordHistory, clientFor } from '../library/windows';
import { ShopWindow } from '../windows/ShopWindow';
import { WindowFrame } from '../components/WindowFrame';
import { PERSONAS } from '../personas';
import { PART_NOTES, PartsToggle, VetoablePart } from '../components/Parts';
import { SCENES, canNext, deriveTruth, shownScene, waitingHint, type Scene, type StoryView, type ViewEvent } from './machine';

const AUTOPLAY = { text: STORY_COMPLAINT, typeAt: STORY_TYPE_AT, sendAt: STORY_SEND_AT };
/**
 * Scenes that move on by themselves, the first time through, after this much quiet time
 * once they are done. Scene 2 (the assistant's work) never does: it is read at the
 * visitor's pace, Next only. Any movement, scroll or focus in the stage restarts the
 * wait; a click or a key stops it for the scene.
 */
export const AUTO_NEXT_MS: Partial<Record<Scene, number>> = { 1: 4000, 4: 5000 };

/** Typing the scene-1 message is the only request the story makes by itself, and only in a visible tab (README). */
const visible = () => typeof document === 'undefined' || document.visibilityState !== 'hidden';

/** Whether this tab is visible now, following visibilitychange: a tab opened in the background types when shown (QA G3). */
function useVisible(): boolean {
  const [shown, setShown] = useState(visible);
  useEffect(() => {
    const on = () => setShown(visible());
    document.addEventListener('visibilitychange', on);
    return () => document.removeEventListener('visibilitychange', on);
  }, []);
  return shown;
}

export function Story({
  view,
  dispatch,
  onSimulation,
  onRestart,
}: {
  view: StoryView;
  dispatch: Dispatch<ViewEvent>;
  onSimulation: () => void;
  /** Start the story again on a fresh sandbox (Replay: a reset every tab hears). */
  onRestart: () => void;
}) {
  const { data } = useSandboxCtx();
  const shown = useVisible();
  const vaseLine = useOrder(STORY_ORDER).detail?.lines.find((l) => l.product.startsWith('Ceramic vase'))?.id ?? null;
  const truth = deriveTruth(data);
  const scene = shownScene(view, truth);
  const meta = SCENES[scene - 1]!;
  const complaintId = truth.complaintId;
  const [held, setHeld] = useState(false);
  // A log edited earlier (Try to break it) cannot verify: the server's check says so, and the scene offers a fresh sandbox.
  const [broken, setBroken] = useState(false);
  useEffect(() => {
    if (scene !== 5) return;
    let live = true;
    void clientFor('nora').verifyAudit().then((r) => live && setBroken(!r.intact), () => undefined);
    return () => {
      live = false;
    };
  }, [scene, data.cellId]);
  const [section, setSection] = useState<Section>('activity');
  const captionRef = useRef<HTMLHeadingElement>(null);
  const firstRender = useRef(true);
  const truthRef = useRef(truth);
  truthRef.current = truth;
  const next = useCallback(() => dispatch({ type: 'next', truth: truthRef.current }), [dispatch]);
  const back = useCallback(() => dispatch({ type: 'back', truth: truthRef.current }), [dispatch]);

  // New scene: reset per-scene flags, move focus to the caption (not on first load).
  useEffect(() => {
    setHeld(false);
    setSection('activity');
    if (firstRender.current) firstRender.current = false;
    else captionRef.current?.focus();
  }, [scene]);

  // Auto-advance 1→2, 2→3, 4→5 the first time through, unless the visitor took over.
  const firstTime = scene === view.seen;
  const autoReady = (scene === 1 && truth.replied) || (scene === 4 && truth.notified);
  const lastActivity = useRef(0);
  useEffect(() => {
    const wait = AUTO_NEXT_MS[scene];
    if (!firstTime || held || !autoReady || wait === undefined) return;
    const readyAt = Date.now();
    const t = setInterval(() => {
      if (Date.now() - Math.max(readyAt, lastActivity.current) >= wait) next();
    }, 250);
    return () => clearInterval(t);
  }, [firstTime, held, autoReady, scene, next]);
  const touch = () => {
    lastActivity.current = Date.now();
  };

  // ← → keys, outside text fields.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const t = e.target;
      if (e.altKey || e.metaKey || e.ctrlKey) return;
      if (t instanceof Element && t.closest('input, textarea, select, [contenteditable="true"]')) return;
      if (e.key === 'ArrowRight') next();
      if (e.key === 'ArrowLeft') back();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [next, back]);

  const hint = waitingHint(scene, truth, view.verified);
  const mayNext = canNext(scene, truth, view.verified);
  const typeIt = view.autoplay && truth.stage === 'fresh' && !truth.busyOrder && shown;

  return (
    <div className="story" data-scene={scene}>
      <header className="frame-top">
        <a className="brand" href={import.meta.env.BASE_URL} aria-label="Vetoable sandbox, start">
          <Logo />
          <span className="brand-text">
            <Wordmark /> <span className="brand-sub">sandbox</span>
          </span>
        </a>
        <nav className="progress" aria-label="Story progress">
          <ol>
            {SCENES.map((s) => (
              <li key={s.n} className={s.n < scene ? 'done' : s.n === scene ? 'now' : ''}>
                <button
                  type="button"
                  aria-label={`Scene ${s.n}: ${s.title}`}
                  aria-current={s.n === scene ? 'step' : undefined}
                  disabled={s.n > truth.furthest}
                  onClick={() => dispatch({ type: 'goto', scene: s.n, truth })}
                >
                  <span className="pdot" aria-hidden="true" />
                </button>
              </li>
            ))}
          </ol>
          <span className="progress-label">
            {scene}/5 · {meta.title}
          </span>
        </nav>
        <PartsToggle />
        <button type="button" className="skip linkbtn" onClick={() => dispatch({ type: 'skip' })}>
          Skip to free play ›
        </button>
      </header>
      <div className="caption-wrap">
        <h1 className="caption" ref={captionRef} tabIndex={-1} aria-live="polite">
          {meta.caption}
        </h1>
        <p className="story-guide">{meta.guide}</p>
        {scene === 1 && (
          <button type="button" className="linkbtn small" onClick={onSimulation}>
            What happens without Vetoable? <span className="muted">(simulation)</span>
          </button>
        )}
      </div>
      <main
        className="stage"
        onPointerDown={() => setHeld(true)}
        onKeyDown={() => setHeld(true)}
        onPointerMove={touch}
        onWheel={touch}
        onTouchMove={touch}
        onFocus={touch}
      >
        {scene === 1 && truth.busyOrder && (
          // Refunds on this order from free play: the story would not be about them. Never act on them; offer a fresh one.
          <p className="dead-end" role="status" data-testid="story-busy">
            This sandbox already has refunds on order {STORY_ORDER} from free play.{' '}
            <button type="button" className="btn small" data-action="reset" onClick={(e) => withGesture(e, () => onRestart())}>
              Start the story on a fresh sandbox
            </button>
          </p>
        )}
        {scene === 1 && <ShopWindow orderId={STORY_ORDER} autoplay={typeIt ? AUTOPLAY : null} focusComplaintId={complaintId} />}
        {scene === 2 && (
          <BackOffice section={section} sections={['activity', 'changes', 'sees', 'code']} onSection={setSection} />
        )}
        {scene === 3 && (
          <>
            {truth.closed && (
              // Reject (or a refund that went stale) ends this story's refund: say so and offer a way on (QA B3).
              <p className="dead-end" role="status" data-testid="story-dead-end">
                This refund was {truth.closed}, so the story can’t continue with it.{' '}
                <button type="button" className="btn small" data-action="reset" onClick={(e) => withGesture(e, () => onRestart())}>
                  Start the story again
                </button>{' '}
                <button type="button" className="btn small" onClick={() => dispatch({ type: 'skip' })}>
                  Go to free play
                </button>
              </p>
            )}
            <ApprovalWindow who="nora" focusId={truth.changesetId} only />
          </>
        )}
        {scene === 4 && <ShopWindow orderId={STORY_ORDER} focusComplaintId={complaintId} />}
        {scene === 5 && (
          <div className="proof">
            <WindowFrame persona={PERSONAS.nora} app="Northwind Back Office — History" className="win-history">
              <PersonRoot person="nora" cellId={data.cellId}>
                <VetoablePart note={PART_NOTES.history}>
                  {/* The refund is for the vase (refunds are per item): its line is the record with the history. */}
                  {vaseLine ? <RecordHistory entity="OrderLine" recordKey={String(vaseLine)} /> : null}
                </VetoablePart>
              </PersonRoot>
              {broken && (
                <p className="restart-line" role="status">
                  This sandbox’s history was edited earlier (Try to break it), so it can’t verify.{' '}
                  <button type="button" className="btn small" data-action="reset" onClick={(e) => withGesture(e, () => onRestart())}>
                    Start the story on a fresh sandbox
                  </button>
                </p>
              )}
            </WindowFrame>
            <Setup />
          </div>
        )}
      </main>
      <footer className="frame-bottom">
        <button type="button" className="btn" onClick={back} disabled={scene === 1}>
          ← Back
        </button>
        {hint && (
          <span className="next-hint" role="status">
            {hint}
          </span>
        )}
        <button type="button" className="btn primary" onClick={next} disabled={!mayNext}>
          {scene === 5 ? 'Try to break it →' : 'Next →'}
        </button>
      </footer>
    </div>
  );
}
