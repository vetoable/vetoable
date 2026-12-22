// Screen 2 and Priya's window in free play: Northwind's back office. Sidebar on a laptop, a ☰ menu on a phone.
// The shop's own screens (Orders, Code) are the app's; everything Vetoable shows is Vetoable's own window as it ships
// (@vetoable/elements): the assistant's runs, Priya's changes, the staff chat, what the assistant sees.
import { errorText } from '../api/gesture';
import { withGesture } from '../api/gesture';
import { useState } from 'react';
import { ApiError } from '../api/client';
import { CodePanel, type SnippetName } from '../components/Code';
import { WindowFrame } from '../components/WindowFrame';
import { PART_NOTES, VetoablePart } from '../components/Parts';
import { PersonRoot, RecordBadge } from '../library/windows';
import { formatMoney } from '../lib/format';
import { PERSONAS } from '../personas';
import { useSandboxCtx } from '../state/context';

export type Section = 'activity' | 'orders' | 'changes' | 'chat' | 'sees' | 'code';
const SECTIONS: { id: Section; label: string }[] = [
  { id: 'orders', label: 'Orders' },
  { id: 'activity', label: 'Assistant activity' },
  { id: 'changes', label: 'Approvals' },
  { id: 'chat', label: 'Ask the assistant' },
  { id: 'sees', label: 'What the assistant can see' },
  { id: 'code', label: 'Code' },
];

export function BackOffice({
  section: controlled,
  onSection,
  focusChangesetId,
  tryOwnApprove,
  onOwnRefused,
  codeMark,
  codeTab,
  sections,
}: {
  section?: Section;
  onSection?: (s: Section) => void;
  focusChangesetId?: string | null;
  /** Break-it: Priya may press Approve on her own change, to see the refusal. */
  tryOwnApprove?: boolean;
  onOwnRefused?: () => void;
  codeMark?: Partial<Record<SnippetName, string>>;
  codeTab?: SnippetName;
  /** Which sections the menu offers (the story leaves out Orders: refunding by hand there would derail it, QA B3). */
  sections?: Section[];
}) {
  const [own, setOwn] = useState<Section>(controlled ?? 'activity');
  const section = controlled ?? own;
  const go = (s: Section) => {
    setOwn(s);
    onSection?.(s);
    setMenu(false);
  };
  const [menu, setMenu] = useState(false);
  const { data } = useSandboxCtx();
  return (
    <WindowFrame persona={PERSONAS.priya} app="Northwind Back Office" className="win-office" yourApp>
      <PersonRoot person="priya" cellId={data.cellId}>
        <div className={`office${menu ? ' menu-open' : ''}`}>
          <button type="button" className="office-menu btn" aria-expanded={menu} aria-controls="office-nav" onClick={() => setMenu((m) => !m)}>
            ☰ <span>{SECTIONS.find((s) => s.id === section)?.label}</span>
          </button>
          <nav id="office-nav" className="office-nav" aria-label="Back office" data-part="app">
            <p className="office-brand">Northwind Back Office</p>
            <ul>
              {SECTIONS.filter((s) => !sections || sections.includes(s.id)).map((s) => (
                <li key={s.id}>
                  <button type="button" aria-current={section === s.id ? 'page' : undefined} onClick={() => go(s.id)}>
                    {s.label}
                  </button>
                </li>
              ))}
            </ul>
          </nav>
          <div className="office-main">
            {section === 'activity' && (
              <VetoablePart note={PART_NOTES.trace}>
                <vetoable-agent-runs heading-level={3} />
              </VetoablePart>
            )}
            {section === 'orders' && <Orders />}
            {section === 'changes' && <Changes focusId={focusChangesetId ?? null} tryOwnApprove={!!tryOwnApprove} onOwnRefused={onOwnRefused} />}
            {section === 'chat' && (
              <VetoablePart note={PART_NOTES.staffChat}>
                <vetoable-chat heading-level={3} />
              </VetoablePart>
            )}
            {section === 'sees' && (
              <VetoablePart note={PART_NOTES.sees}>
                <vetoable-agents heading-level={3} />
              </VetoablePart>
            )}
            {section === 'code' && <CodePanel initial={codeTab ?? 'setup'} mark={codeMark} />}
          </div>
        </div>
      </PersonRoot>
    </WindowFrame>
  );
}

function Orders() {
  const { api, data } = useSandboxCtx();
  const [busy, setBusy] = useState<number | null>(null);
  const [note, setNote] = useState<string | null>(null);
  return (
    <div className="orders" data-part="app">
      <h3>Orders</h3>
      <p className="muted">The shop’s ordinary screen. Changes here do not go through the assistant or Vetoable.</p>
      <div className="scroll">
        <table className="grid">
          <thead>
            <tr>
              <th scope="col">Order</th>
              <th scope="col">Customer</th>
              <th scope="col">Total</th>
              <th scope="col">Refunded</th>
              <th scope="col">Status</th>
              <th scope="col">
                <span className="vh">Actions</span>
              </th>
            </tr>
          </thead>
          <tbody>
            {data.orders.map((o) => (
              <tr key={o.id}>
                <th scope="row">{o.id}</th>
                <td>{o.customer}</td>
                <td>{formatMoney(o.total)}</td>
                <td>{formatMoney(o.refunded)}</td>
                <td>
                  {o.status} <RecordBadge entity="Order" recordKey={String(o.id)} />
                </td>
                <td>
                  <button
                    type="button"
                    className="btn small"
                    data-action="meanwhile"
                    disabled={busy !== null || o.refunded + 20 > o.total}
                    onClick={(e) => withGesture(e, async () => {
                      setBusy(o.id);
                      try {
                        const r = await api.meanwhile(o.id, 20);
                        setNote(r.detail);
                      } catch (e) {
                        setNote(errorText(e));
                      } finally {
                        setBusy(null);
                      }
                    })}
                  >
                    Refund $20 by hand<span className="vh"> on order {o.id}</span>
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {note && (
        <p role="status" className="note-line">
          {note}
        </p>
      )}
    </div>
  );
}

/**
 * Priya's changes, as Vetoable shows them to their author (<vetoable-changes view="mine">): no Approve - the author never
 * approves their own. Break-it "own" adds one button of the sandbox's that asks the server anyway, to show its refusal.
 */
function Changes({ focusId, tryOwnApprove, onOwnRefused }: { focusId: string | null; tryOwnApprove: boolean; onOwnRefused?: () => void }) {
  const { api, data } = useSandboxCtx();
  const [busy, setBusy] = useState(false);
  const [refusal, setRefusal] = useState<string | null>(null);
  const own = tryOwnApprove ? ([...data.changesets].reverse().find((c) => c.status === 'waiting' && c.author.id === 'priya') ?? null) : null;
  return (
    <div className="changes">
      {own && (
        <div className="cc-actions try-own">
          <button
            type="button"
            className="btn danger"
            data-action="approve"
            disabled={busy}
            onClick={(e) =>
              withGesture(e, async () => {
                setBusy(true);
                setRefusal(null);
                try {
                  await api.approve(own.id, 'priya', own.version);
                  setRefusal('The server accepted it — that should never happen.');
                } catch (e) {
                  setRefusal(e instanceof ApiError ? e.display : errorText(e)); // the words, never a status code (QA pass 6, P14)
                  onOwnRefused?.();
                } finally {
                  setBusy(false);
                }
              })
            }
          >
            Approve (try it)<span className="vh">: {own.title}</span>
          </button>
          {refusal && (
            <p className="cc-error" role="alert" data-testid="own-refusal">
              {refusal}
            </p>
          )}
        </div>
      )}
      <VetoablePart note={PART_NOTES.approval}>
        <vetoable-changes view="mine" detail="inline" selected={focusId ?? own?.id ?? null} heading-level={3} />
      </VetoablePart>
    </div>
  );
}
