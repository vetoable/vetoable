// The client's only state about changes: a projection of the server's answers by (id, version) (design §4, rule U2).
// A smaller version never overwrites a bigger one, so an answer that arrives late cannot make a window flash back. The
// same version replaces: rights (can*) are re-read on every answer and may change without a new version - except that a
// list item never replaces the change's own answer of the same version: a list does not carry effect texts,
// outOfDate or the "now" values, so it takes only the rights from it (sandbox QA pass 6, P2-P3). There are no optimistic
// statuses: only what the server answered is put here.
import type { Change } from './types.js';

/** Called with the change the cache now holds, or null when the server no longer shows it to this person. */
export type ChangeListener = (change: Change | null) => void;

/** What windows may do with the cache: read (review E4-1). Only the server's answers write it, inside the client. */
export interface ChangeReader {
  get(id: string): Change | undefined;
  isGone(id: string): boolean;
}

function sameRights(a: Change, b: Change): boolean {
  return a.can.approve === b.can.approve && a.can.withdraw === b.can.withdraw && a.can.apply === b.can.apply && a.can.revert === b.can.revert;
}

export class ChangeCache {
  /** A viewer's cache: every change it holds reads as nothing this person may do (a read-only console). */
  constructor(private readonly readOnly = false) {}

  private readonly byId = new Map<string, Change>();
  private readonly listeners = new Map<string, Set<ChangeListener>>();
  /** Ids the server no longer shows this person (404): a window says so instead of showing an old copy. */
  private readonly gone = new Set<string>();

  get(id: string): Change | undefined {
    return this.byId.get(id);
  }

  isGone(id: string): boolean {
    return this.gone.has(id);
  }

  /** Puts an answer; returns what the cache holds afterwards (the newer of the two). */
  put(change: Change): Change {
    if (this.readOnly) change = { ...change, can: { approve: false, withdraw: false, apply: false, revert: false }, canTakeBack: false };
    const held = this.byId.get(change.id);
    if (held && held.version > change.version) return held;
    if (held && held.version === change.version && held.detail === 'own' && change.detail === 'list') {
      if (sameRights(held, change)) return held;
      change = { ...held, can: change.can };
    }
    this.byId.set(change.id, change);
    this.gone.delete(change.id);
    for (const l of [...(this.listeners.get(change.id) ?? [])]) l(change);
    return change;
  }

  /** The server answered 404 for this id: forget it and tell its windows (they show "no longer available to you"). */
  forget(id: string): void {
    this.byId.delete(id);
    this.gone.add(id);
    for (const l of [...(this.listeners.get(id) ?? [])]) l(null);
  }

  subscribe(id: string, listener: ChangeListener): () => void {
    let set = this.listeners.get(id);
    if (!set) this.listeners.set(id, (set = new Set()));
    set.add(listener);
    return () => {
      set.delete(listener);
      if (set.size === 0) this.listeners.delete(id);
    };
  }

  /** Ids some window is showing now: re-read after a resync, a reconnect or a poll. */
  watched(): string[] {
    return [...this.listeners.keys()];
  }

  /** A frozen read-only view: no put, no forget, no subscribe. */
  reader(): ChangeReader {
    return Object.freeze({ get: (id: string) => this.get(id), isGone: (id: string) => this.isGone(id) });
  }
}
