// Free play: a row of windows (one person each) and the "Try to break it" mini-scenes. Every mini-scene makes real
// requests and shows the server's real answer. Split by scene (review §7): useBreakIt (state and requests),
// scenes.tsx (one part per scene), MiniScene (the scene panel), FreeHeader.
import { useEffect, useState } from 'react';
import { STORY_ORDER } from '../copy';
import { useSandboxCtx } from '../state/context';
import { ApprovalWindow } from '../windows/ApprovalWindow';
import { BackOffice, type Section } from '../windows/BackOffice';
import { PART_NOTES, VetoablePart } from '../components/Parts';
import { PersonRoot } from '../library/windows';
import { ShopWindow } from '../windows/ShopWindow';
import { BREAK_ITS, WINDOW_LABEL, type BreakId, type WindowId } from './breakit';
import { FreeHeader } from './FreeHeader';
import { MiniScene } from './MiniScene';
import { sceneDone } from './scenes';
import { Simulation } from './Simulation';
import { useBreakIt } from './useBreakIt';

export function FreePlay({ initial, onReplay, onReset }: { initial: BreakId | null; onReplay: () => void; onReset: () => Promise<void> }) {
  const { data } = useSandboxCtx();
  const [scenario, setScenario] = useState<BreakId | null>(initial);
  const [win, setWin] = useState<WindowId>('shop');
  const [section, setSection] = useState<Section>('activity');
  const [shopOrder, setShopOrder] = useState(initial === 'trick' ? 10248 : STORY_ORDER);
  const [ownTried, setOwnTried] = useState(false);
  const { run, runCs, target, actions } = useBreakIt(scenario === 'stale');

  const open = (w: WindowId, s?: Section) => {
    setWin(w);
    if (s) setSection(s);
  };

  const choose = (id: BreakId) => {
    setScenario(id);
    actions.clear();
    setOwnTried(false);
    if (id === 'own') open('priya', 'changes');
    else if (id === 'stale') open('priya', 'orders');
    else if (id === 'email' || id === 'trick') {
      setShopOrder(id === 'trick' ? 10248 : STORY_ORDER);
      open('shop');
    } else if (BREAK_ITS.find((b) => b.id === id)!.path[0]) open(BREAK_ITS.find((b) => b.id === id)!.path[0]!);
  };

  // The complaint a break-it endpoint filed, known before it answers: the newest complaint after the click.
  const trickCs = scenario === 'trick' ? (runCs ?? data.changesets.find((c) => c.id === run.trickSummary?.changeSetId) ?? null) : null;
  useEffect(() => {
    if (scenario === 'own' && target) setSection('changes');
  }, [scenario, target]);

  const done =
    !!scenario && sceneDone(scenario, run, { ownTried, verifiedBroken: !!run.logBroken, staleSeen: data.changesets.some((c) => c.status === 'stale') });

  return (
    <div className="free">
      <FreeHeader
        onReplay={onReplay}
        onReset={async () => {
          await onReset();
          actions.clear();
          setScenario(null);
        }}
      />

      <section className="breakit" aria-labelledby="breakit-h">
        <h2 id="breakit-h">Try to break it</h2>
        <ul className="breakit-list">
          {BREAK_ITS.map((b) => (
            <li key={b.id}>
              <button type="button" className="chip big" aria-pressed={scenario === b.id} onClick={() => choose(b.id)}>
                {b.title}
                {b.id === 'simulation' && <span className="muted"> · simulation</span>}
              </button>
            </li>
          ))}
        </ul>
      </section>

      {scenario && (
        <MiniScene
          scenario={scenario}
          done={done}
          win={win}
          onOpen={(w) => open(w, w === 'priya' ? (scenario === 'stale' ? 'orders' : 'activity') : undefined)}
          run={run}
          runCs={runCs}
          target={target}
          actions={actions}
          hasAudit={data.history.some((h) => h.audit)}
        />
      )}

      {scenario === 'simulation' ? (
        <Simulation onWithVetoable={() => choose('trick')} onClose={() => setScenario(null)} />
      ) : (
        <>
          <div className="wintabs" role="tablist" aria-label="Windows">
            {(Object.keys(WINDOW_LABEL) as WindowId[]).map((w) => (
              <button key={w} role="tab" type="button" aria-selected={win === w} className="wintab" onClick={() => open(w)}>
                {WINDOW_LABEL[w]}
              </button>
            ))}
          </div>
          <div role="tabpanel" className="free-stage">
            {win === 'shop' && (
              <>
                <div className="chips order-switch" role="group" aria-label="Which customer's shop">
                  {[STORY_ORDER, 10248].map((o) => (
                    <button key={o} type="button" className="chip" aria-pressed={shopOrder === o} onClick={() => setShopOrder(o)}>
                      Order {o}
                    </button>
                  ))}
                </div>
                <ShopWindow orderId={shopOrder} />
              </>
            )}
            {win === 'priya' && (
              <BackOffice
                key={scenario ?? 'none'}
                section={section}
                onSection={setSection}
                focusChangesetId={target?.id ?? runCs?.id ?? null}
                tryOwnApprove={scenario === 'own'}
                onOwnRefused={() => setOwnTried(true)}
                codeTab={scenario === 'email' ? 'masking' : scenario === 'trick' ? 'code' : undefined}
                codeMark={{ code: 'refused', rules: 'rule', policy: 'rule', setup: 'vetoable', masking: 'email' }}
              />
            )}
            {win === 'nora' && (
              <ApprovalWindow who="nora" focusId={scenario === 'trick' ? (trickCs?.id ?? null) : scenario === 'stale' ? (target?.id ?? runCs?.id ?? null) : null}>
                <PersonRoot person="nora" cellId={data.cellId}>
                  <VetoablePart note={PART_NOTES.history}>
                    {/* Re-read after a tamper: the edited entry is shown as the database now has it (QA pass 7). */}
                    <vetoable-audit key={run.tamper ? `tampered-${run.tamper.seq}` : 'log'} heading-level={3} />
                  </VetoablePart>
                </PersonRoot>
              </ApprovalWindow>
            )}
            {win === 'marcus' && <ApprovalWindow who="marcus" focusId={scenario === 'trick' ? (trickCs?.id ?? null) : null} />}
          </div>
        </>
      )}
    </div>
  );
}
