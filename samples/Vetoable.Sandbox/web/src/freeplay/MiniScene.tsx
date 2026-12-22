// The mini-scene of the chosen break-it: task (then result), its actions, the windows it goes through, the code moment.
import { CodeBlock } from '../components/Code';
import { BREAK_ITS, WINDOW_LABEL, type BreakId, type WindowId } from './breakit';
import { SCENE_ACTIONS, captionFor, codeMomentFor, type SceneProps } from './scenes';

export function MiniScene({
  scenario,
  done,
  win,
  onOpen,
  ...props
}: SceneProps & { scenario: BreakId; done: boolean; win: WindowId; onOpen: (w: WindowId) => void }) {
  const meta = BREAK_ITS.find((b) => b.id === scenario)!;
  const Actions = SCENE_ACTIONS[scenario];
  const code = codeMomentFor(scenario);
  return (
    <section className="mini" aria-live="polite" aria-label={meta.title}>
      <p className="mini-caption" data-testid="mini-caption">
        {done ? captionFor(meta.id, meta.caption, props.run) : meta.task}
      </p>
      {Actions && (
        <div className="mini-actions">
          <Actions {...props} />
        </div>
      )}
      {props.run.error && (
        <p className="cc-error" role="alert">
          {props.run.error}
        </p>
      )}
      {meta.path.length > 1 && (
        <ol className="path" aria-label="Windows in this scene">
          {meta.path.map((w) => (
            <li key={w}>
              <button type="button" className="linkbtn small" aria-current={win === w ? 'true' : undefined} onClick={() => onOpen(w)}>
                {WINDOW_LABEL[w]}
              </button>
            </li>
          ))}
        </ol>
      )}
      {code.length > 0 && (props.run.complaintId || scenario === 'trick') && (
        <div className="mini-code">
          {code.map((c) => (
            <CodeBlock key={c.id} name={c.id} mark={c.mark} around={2} />
          ))}
        </div>
      )}
    </section>
  );
}
