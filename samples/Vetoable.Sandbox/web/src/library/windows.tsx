// The library's windows (@vetoable/elements, the shipped ones), each signed in as one of the shop's people. The sandbox
// shows them as they ship: no copies. One client per person and sandbox; a new sandbox (reset) makes new ones.
import '@vetoable/elements';
import { VetoableClient } from '@vetoable/elements';
import { useEffect, useRef, useState, useSyncExternalStore, type ReactNode } from 'react';
import type { PersonId } from '../api/types';

/**
 * Each person's token, per sandbox (from POST /sandbox/session and /sandbox/reset). A token signs in to its own sandbox only:
 * when this tab moves to another sandbox (its own reset, or another tab's Reset or Replay), the windows wait for that
 * sandbox's tokens and get new clients - never the old sandbox's tokens, which only meet 410 (QA pass 6, P1).
 */
const tokens = new Map<string, Partial<Record<PersonId, string>>>();
let cell = '';
const clients = new Map<string, VetoableClient>();
const listeners = new Set<() => void>();
type Transport = { fetch: typeof fetch; eventSource: import('@vetoable/client').EventSourceFactory };
let transport: ((person: PersonId) => Transport) | null = null;

function closeAll(): void {
  for (const c of clients.values()) c.close(); // their event streams too
  clients.clear();
}

/** Mock mode: the windows talk to the in-browser fake instead of a server (api.libraryTransport). */
export function setTransport(make: ((person: PersonId) => Transport) | null): void {
  transport = make;
  closeAll();
  for (const l of listeners) l();
}

/** The session answered: the people's tokens for this cell. A new cell gets new clients (nothing cached from the old one). */
export function setPeople(cellId: string, personTokens: Partial<Record<PersonId, string>>): void {
  if (cellId !== cell) {
    closeAll();
    for (const id of [...tokens.keys()]) if (id !== cellId) tokens.delete(id);
  }
  cell = cellId;
  tokens.set(cellId, { ...tokens.get(cellId), ...personTokens });
  for (const l of listeners) l();
}

/** The sandbox whose tokens the windows hold now. */
export const peopleCell = (): string => cell;

function subscribe(l: () => void): () => void {
  listeners.add(l);
  return () => listeners.delete(l);
}

/** The library's client for this person in the sandbox the tab is on: token sign-in with that sandbox's token. */
export function clientFor(person: PersonId): VetoableClient {
  const forCell = cell;
  const key = `${forCell}|${person}`;
  let c = clients.get(key);
  if (!c) {
    // No polling: the page event stream (/vetoable/events, per cell) tells the windows what changed.
    c = new VetoableClient({ baseUrl: '/vetoable', auth: { token: async () => tokens.get(forCell)?.[person] ?? '' }, ...(transport?.(person) ?? {}) });
    clients.set(key, c);
  }
  return c;
}

/** The windows that show what they open themselves (inline): their own vetoable-open / vetoable-open-run are theirs. */
const OPENS_INLINE = new Set(['VETOABLE-CHANGES', 'VETOABLE-INBOX', 'VETOABLE-AGENT-RUNS']);
type Opened = { kind: 'change'; id: string } | { kind: 'run'; id: string };

/**
 * <vetoable-root> for one person: every window inside it signs in as them. Keyed by the cell, so a new sandbox starts fresh;
 * until the tab holds that sandbox's tokens it draws nothing rather than windows signed in to the old one.
 *
 * The host's side of vetoable-open and vetoable-open-run (QA pass 6, P7): a badge, an audit entry, a history title or a
 * card's "How the assistant got here" asks the app to open a change or a run. Here it opens right above the windows, as
 * Vetoable's own card or run, for this person - so no link does nothing, and a decided change can always be found again.
 */
export function PersonRoot({ person, cellId, children }: { person: PersonId; cellId: string; children: ReactNode }) {
  // Mock mode signs in through its transport, not tokens.
  const ready = useSyncExternalStore(subscribe, () => transport !== null || (cell === cellId && !!tokens.get(cellId)?.[person]));
  const [opened, setOpened] = useState<Opened | null>(null);
  const panel = useRef<HTMLElement | null>(null);
  const wrap = useRef<HTMLDivElement | null>(null);
  useEffect(() => setOpened(null), [cellId]);
  useEffect(() => {
    const el = wrap.current;
    if (!el) return;
    const open = (kind: Opened['kind']) => (e: Event) => {
      const origin = e.composedPath()[0];
      if (origin instanceof HTMLElement && OPENS_INLINE.has(origin.tagName)) return; // the list shows it itself
      const d = (e as CustomEvent<{ changeId?: string | null; runId?: string | null }>).detail;
      const id = kind === 'change' ? d?.changeId : d?.runId;
      if (!id) return;
      e.preventDefault();
      e.stopPropagation(); // one person's root opens it, not an outer one too
      setOpened({ kind, id });
    };
    const change = open('change');
    const run = open('run');
    el.addEventListener('vetoable-open', change);
    el.addEventListener('vetoable-open-run', run);
    return () => {
      el.removeEventListener('vetoable-open', change);
      el.removeEventListener('vetoable-open-run', run);
    };
  }, [ready]);
  useEffect(() => {
    if (opened) panel.current?.scrollIntoView?.({ block: 'nearest', behavior: 'smooth' });
  }, [opened]);
  if (!ready) return <p className="muted windows-wait" role="status">Opening the new sandbox…</p>;
  return (
    <vetoable-root key={`${cellId}|${person}`} client={clientFor(person)} currency="USD">
      <div ref={wrap} className="person-root">
        {opened && (
          <section ref={panel} className="opened" aria-label={opened.kind === 'change' ? 'Opened change' : 'Opened assistant run'} data-part="vetoable">
            <div className="opened-head">
              <span className="opened-title">{opened.kind === 'change' ? 'The change' : 'How the assistant got here'}</span>
              <button type="button" className="btn opened-close" onClick={() => setOpened(null)}>
                Close
              </button>
            </div>
            {opened.kind === 'change' ? <vetoable-change key={opened.id} change-id={opened.id} /> : <vetoable-agent-run key={opened.id} run-id={opened.id} />}
          </section>
        )}
        {children}
      </div>
    </vetoable-root>
  );
}

/** A record's tags take `key` as an attribute, a name React keeps for itself: set it on the element directly. */
const withKey = (recordKey: string) => (el: HTMLElement | null) => el?.setAttribute('key', recordKey);

/** <vetoable-record-badge>: the small sign on a record's row that a change waits for it. */
export function RecordBadge({ entity, recordKey }: { entity: string; recordKey: string }) {
  return <vetoable-record-badge ref={withKey(recordKey)} entity={entity} />;
}

/** <vetoable-record-history>: everything that happened to one record through Vetoable, and its log checked on the server. */
export function RecordHistory({ entity, recordKey, limit }: { entity: string; recordKey: string; limit?: number }) {
  return <vetoable-record-history ref={withKey(recordKey)} entity={entity} limit={limit} heading-level={3} />;
}
