// Which parts of the screen Vetoable provides and which are the customer's own app.
// "Your app" is a neutral tag; "✓ Vetoable" is red. The header toggle outlines the
// Vetoable parts and dims the app around them. In the story each Vetoable part
// carries one line saying what it is, truthfully (see PART_NOTES).
import { createContext, useContext, useId, type ReactNode } from 'react';

export interface PartsState {
  /** "Show what Vetoable adds" is on. */
  show: boolean;
  /** Inside the story: Vetoable parts carry their one-line note. */
  story: boolean;
  setShow: (on: boolean) => void;
}

export const PartsContext = createContext<PartsState>({ show: false, story: false, setShow: () => {} });

export function AppTag() {
  return (
    <span className="tag tag-app" data-testid="tag-app">
      Your app
    </span>
  );
}

export function VetoableTag() {
  return (
    <span className="tag tag-vetoable" data-testid="tag-vetoable">
      <span aria-hidden="true">✓ </span>Vetoable
    </span>
  );
}

/**
 * A part Vetoable provides: its tag; in the story its technical note (which window, which package) only once the visitor
 * turns on "Show what Vetoable adds" - the scene's own words stay plain for someone who is not a developer.
 */
export function VetoablePart({ note, children, className = '' }: { note?: ReactNode; children: ReactNode; className?: string }) {
  const { story, show } = useContext(PartsContext);
  return (
    <div className={`vpart ${className}`} data-part="vetoable">
      <p className="part-line">
        <VetoableTag />
        {story && show && note && <span className="part-note">{note}</span>}
      </p>
      {children}
    </div>
  );
}

/** The header switch. */
export function PartsToggle() {
  const { show, setShow } = useContext(PartsContext);
  const id = useId();
  return (
    <button type="button" role="switch" aria-checked={show} aria-describedby={id} className="parts-toggle" onClick={() => setShow(!show)}>
      <span className="switch" aria-hidden="true">
        <span />
      </span>
      Show what Vetoable adds
      <span id={id} className="vh">
        Outlines the parts Vetoable provides and dims your own app around them.
      </span>
    </button>
  );
}

/**
 * The notes, one per Vetoable part (EN, as on screen). Truthful as of today: the library's
 * HTTP API is /vetoable/changesets and the only ready-made UI component is the Blazor
 * <VetoableApprovals/>. The trace, history + Verify and the agent's view are Vetoable data
 * (its logs) served by this sandbox host today; that API moves into the library before v0.1.
 */
export const PART_NOTES = {
  approval: (
    <>
      Vetoable’s own window, as shipped: <code>&lt;vetoable-inbox&gt;</code> and <code>&lt;vetoable-change&gt;</code> from <code>@vetoable/elements</code>.
    </>
  ),
  trace: (
    <>
      Vetoable’s own window: <code>&lt;vetoable-agent-runs&gt;</code>, every step the assistant took, from the library’s run log.
    </>
  ),
  history: (
    <>
      Vetoable’s own windows: <code>&lt;vetoable-record-history&gt;</code> and <code>&lt;vetoable-audit&gt;</code>, the hash-chained log checked on the server.
    </>
  ),
  sees: (
    <>
      Vetoable’s own window: <code>&lt;vetoable-agents&gt;</code>, the assistant’s tools and exactly what they answer.
    </>
  ),
  staffChat: (
    <>
      Vetoable’s own window: <code>&lt;vetoable-chat&gt;</code>, the staff chat - the assistant acts for the person signed in.
    </>
  ),
  chat: <>Your app’s own customer chat: the shop’s, not Vetoable’s.</>,
} as const;
