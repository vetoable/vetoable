// Screen 3 and the approvers' windows in free play: one person's approvals, as Vetoable ships them - <vetoable-inbox>
// (what waits for this person, each change's card beside the list) or, in the story, the one change's <vetoable-change>.
// The persona is a constant of the window: its windows sign in as that person (their token) and nothing on screen can
// change who they are. Every decision is the library's own button, behind its own click-only gesture guard.
import type { ReactNode } from 'react';
import { WindowFrame } from '../components/WindowFrame';
import { PART_NOTES, VetoablePart } from '../components/Parts';
import { PersonRoot } from '../library/windows';
import { PERSONAS } from '../personas';
import { useSandboxCtx } from '../state/context';

export function ApprovalWindow({
  who,
  focusId,
  only,
  children,
}: {
  who: 'nora' | 'marcus';
  /** Open this change first (break-it scenes); with only, show it alone (the story). */
  focusId?: string | null;
  /** The story: only its own refund is shown here; free-play refunds stay in free play (QA F5). */
  only?: boolean;
  children?: ReactNode;
}) {
  const persona = who === 'nora' ? PERSONAS.nora : PERSONAS.marcus;
  const { data } = useSandboxCtx();
  return (
    <WindowFrame persona={persona} app="Northwind Back Office — Approvals" className="win-approvals">
      <PersonRoot person={who} cellId={data.cellId}>
        <div className="approvals">
          <VetoablePart note={PART_NOTES.approval} className="approvals-inbox">
            {only ? (
              focusId ? (
                <vetoable-change change-id={focusId} heading-level={3} />
              ) : (
                <p className="nothing-yet">The refund is on its way here.</p>
              )
            ) : (
              <vetoable-inbox detail="inline" selected={focusId ?? null} heading-level={3} />
            )}
          </VetoablePart>
          {children}
        </div>
      </PersonRoot>
    </WindowFrame>
  );
}
