// The card's data side as a Lit reactive controller: follows one change id - shows the cached copy at once, re-reads it
// with this person's rights, and keeps it current through the client's watch (U2, U3). A 404 means the change is no longer
// this person's ("gone"). It never writes: decisions stay in vetoable-change.ts, inside the click that asked for them.
import type { ReactiveController, ReactiveControllerHost } from 'lit';
import { ApiError, type Change, type GuardedClient } from '@vetoable/client';

/** What the controller needs from its window: the client (found once connected) and the words for a failure. */
export interface FollowDeps {
  api: () => GuardedClient;
  errorText: (e: unknown) => { text: string };
}

export class ChangeFollower implements ReactiveController {
  change: Change | null = null;
  gone = false;
  loadError: string | null = null;
  private watching: string | null = null;
  /** The version whose own answer was last asked for: a list copy of it does not ask again. */
  private readVersion: number | null = null;
  private unwatch: (() => void) | null = null;

  constructor(
    private readonly host: ReactiveControllerHost,
    private readonly deps: FollowDeps,
  ) {
    host.addController(this);
  }

  get id(): string | null {
    return this.watching;
  }

  /** Follow this id (or nothing); a new id starts from what the cache holds. */
  follow(id: string | null): void {
    if (id === this.watching) return;
    this.stop();
    this.change = null;
    this.gone = false;
    this.loadError = null;
    this.readVersion = null;
    this.watching = id;
    if (id) {
      this.change = this.deps.api().changes.get(id) ?? null;
      this.unwatch = this.deps.api().watch(id, (c) => {
        this.gone = c === null;
        this.change = c;
        // A list brought a newer version: the card reads that version's own answer (effects, outOfDate, now).
        if (c && c.detail === 'list' && c.version !== this.readVersion) void this.reload();
        this.host.requestUpdate();
      });
      void this.reload();
    }
    this.host.requestUpdate();
  }

  /** Re-read the change now (a read: no gesture). */
  async reload(): Promise<void> {
    const id = this.watching;
    if (!id) return;
    this.loadError = null;
    this.readVersion = this.change?.version ?? null;
    this.host.requestUpdate();
    try {
      const own = await this.deps.api().getChangeSet(id);
      if (id === this.watching) this.readVersion = own.version;
    } catch (e) {
      if (id !== this.watching) return;
      if (e instanceof ApiError && e.status === 404) this.gone = true;
      else this.loadError = this.deps.errorText(e).text;
      this.host.requestUpdate();
    }
  }

  markGone(): void {
    this.gone = true;
    this.host.requestUpdate();
  }

  hostConnected(): void {
    // Reconnected: follow again what was followed.
    if (this.watching && !this.unwatch) {
      const id = this.watching;
      this.watching = null;
      this.follow(id);
    }
  }

  hostDisconnected(): void {
    this.stop();
  }

  private stop(): void {
    this.unwatch?.();
    this.unwatch = null;
  }
}
