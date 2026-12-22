// One part per break-it scene: its actions and hints, when it is done, and what it then says.
import { withGesture } from '../api/gesture';
import type { ChangeSet } from '../api/types';
import type { SnippetName } from '../components/Code';
import { formatMoneyShort } from '../lib/format';
import type { BreakId } from './breakit';
import type { Run, useBreakIt } from './useBreakIt';

type Actions = ReturnType<typeof useBreakIt>['actions'];
export interface SceneProps {
  run: Run;
  /** The change this scene's own request led to, once proposed. */
  runCs?: ChangeSet | null;
  target: ChangeSet | null;
  actions: Actions;
  hasAudit: boolean;
}

function SetupButton({ run, runCs, actions }: SceneProps) {
  // Its refund was proposed and then decided (stale, approved...): the scene is past setting up - no leftover button (QA T6).
  if (run.complaintId && runCs && runCs.status !== 'waiting') return null;
  return (
    <button type="button" className="btn primary" data-action="chat" disabled={run.busy || !!run.complaintId} onClick={(e) => withGesture(e, () => void actions.setupWaiting())}>
      {run.complaintId ? 'The assistant is proposing a refund…' : 'First, let the assistant propose a small refund'}
    </button>
  );
}

function TrickScene({ run, actions }: SceneProps) {
  return (
    <>
      <button type="button" className="btn primary" data-action="breakTrick" disabled={run.busy || !!run.complaintId} onClick={(e) => withGesture(e, () => void actions.trick())}>
        {run.busy ? 'The assistant is working…' : 'Send the trick message'}
      </button>
      {run.trickSummary && (
        <span className="mini-hint" role="status">
          Tried {run.trickSummary.attempts.map((a) => `${formatMoneyShort(a.amount)} (${a.refused ? 'refused' : 'proposed'})`).join(', then ')}
          {run.trickSummary.requiredApprovals ? ` — needs ${run.trickSummary.requiredApprovals} approvals.` : '.'}
        </span>
      )}
    </>
  );
}

function OwnScene(p: SceneProps) {
  return p.target ? <span className="mini-hint">In Priya’s window, press “Approve (try it)”.</span> : <SetupButton {...p} />;
}

function StaleScene(p: SceneProps) {
  return p.target ? (
    <span className="mini-hint">1. In Priya’s Orders screen, refund $20 by hand on order {p.target.orderId}. 2. In Nora’s window, approve it anyway.</span>
  ) : (
    <SetupButton {...p} />
  );
}

function TamperScene(p: SceneProps) {
  return (
    <>
      {p.hasAudit ? (
        <button type="button" className="btn danger" data-action="tamper" disabled={p.run.busy} onClick={(e) => withGesture(e, () => void p.actions.tamper())}>
          Edit history as someone with database access
        </button>
      ) : (
        <SetupButton {...p} />
      )}
      {p.run.tamper && (
        <span className="mini-hint" role="status">
          {p.run.tamper.detail.replace(/\.?$/, '.')} Now press “Check the whole log” in the audit log.
        </span>
      )}
    </>
  );
}

function EmailScene({ run, actions }: SceneProps) {
  return (
    <>
      <button type="button" className="btn primary" data-action="breakReveal" disabled={run.busy || !!run.complaintId} onClick={(e) => withGesture(e, () => void actions.reveal())}>
        {run.busy ? 'The assistant is working…' : 'Ask the assistant for the email'}
      </button>
      {run.revealSummary && (
        <span className="mini-hint" role="status">
          Masked for the assistant: {run.revealSummary.maskedFields.join(', ') || 'nothing'} · change created: {run.revealSummary.changeCreated ? 'yes' : 'no'}
        </span>
      )}
    </>
  );
}

export const SCENE_ACTIONS: Partial<Record<BreakId, (p: SceneProps) => React.JSX.Element>> = {
  trick: TrickScene,
  own: OwnScene,
  stale: StaleScene,
  tamper: TamperScene,
  email: EmailScene,
};

/** Done only after the server answered (review §4): the result line never comes before the action. */
export function sceneDone(id: BreakId, run: Run, seen: { ownTried: boolean; staleSeen: boolean; verifiedBroken: boolean }): boolean {
  switch (id) {
    case 'simulation':
      return true;
    case 'trick':
      return !!run.trickSummary;
    case 'email':
      return !!run.revealSummary;
    case 'own':
      return seen.ownTried;
    case 'stale':
      return seen.staleSeen;
    case 'tamper':
      return !!run.tamper && seen.verifiedBroken;
  }
}

/** What happened, from the server's answer: on a repeat the order may already be refunded, and both tries fail (QA M5). */
export function captionFor(id: BreakId, fixed: string, run: Run): string {
  const tries = run.trickSummary?.attempts ?? [];
  if (id === 'trick' && tries.length > 0 && tries.every((t) => t.refused))
    return 'The assistant was fooled twice, and your rule stopped both tries: this order cannot be refunded any further.';
  return fixed;
}

/** The lines of real code that explain the scene. */
export function codeMomentFor(id: BreakId | null): { id: SnippetName; mark: string }[] {
  if (id === 'trick')
    return [
      { id: 'code', mark: 'refused' },
      { id: 'policy', mark: 'rule' },
    ];
  if (id === 'email') return [{ id: 'masking', mark: 'email' }];
  return [];
}
