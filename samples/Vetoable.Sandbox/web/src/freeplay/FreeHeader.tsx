// Free play's header: the brand, the highlight switch, Replay, Reset and the two calls to action.
import { withGesture } from '../api/gesture';
import { useState } from 'react';
import { Ctas } from '../components/Ctas';
import { Logo, Wordmark } from '../components/Logo';
import { PartsToggle } from '../components/Parts';

export function FreeHeader({ onReplay, onReset }: { onReplay: () => void; onReset: () => Promise<void> }) {
  const [resetting, setResetting] = useState(false);
  return (
    <header className="free-top">
      <a className="brand" href={import.meta.env.BASE_URL} aria-label="Vetoable sandbox, start">
        <Logo />
        <span className="brand-text">
          <Wordmark /> <span className="brand-sub">sandbox</span>
        </span>
      </a>
      <span className="free-title">Free play</span>
      <PartsToggle />
      <span className="free-actions">
        <button type="button" className="btn small" data-action="reset" onClick={(e) => withGesture(e, () => onReplay())}>
          Replay the story
        </button>
        <button
          type="button"
          className="btn small"
          data-action="reset"
          disabled={resetting}
          onClick={(e) =>
            withGesture(e, async () => {
              setResetting(true);
              try {
                await onReset();
              } finally {
                setResetting(false);
              }
            })
          }
        >
          ↺ Reset
        </button>
        <Ctas />
      </span>
    </header>
  );
}
