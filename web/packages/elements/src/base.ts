// What every window shares: finding its client (design §3: the nearest <vetoable-root>, else Vetoable.configure, else
// /vetoable with cookies), holding it only through the gesture guard (U10), the connection banner, the language, and its
// DOM events (vetoable-open, vetoable-decided, vetoable-error: bubbles, composed).
import { LitElement, type PropertyDeclarations } from 'lit';
import { ApiError, NoGestureError, getClient, guardWrites, type ConnectionState, type GuardedClient, type ServerText, type VetoableClient } from '@vetoable/client';
import { msg, serverText, type MessageKey, type Params } from './messages.js';
import type { Words } from './change/describe.js';

/** The parent across shadow roots. */
function up(n: Node): Node | null {
  return n.parentNode ?? (n instanceof ShadowRoot ? n.host : null);
}

/** <vetoable-root base-url="/vetoable">: one configuration for the windows inside it. A host with token sign-in sets .client. */
export class VetoableRoot extends HTMLElement {
  /** A client made by the host (e.g. new VetoableClient({ auth: { token } })); otherwise the shared one for base-url. */
  client: VetoableClient | null = null;

  resolveClient(): VetoableClient {
    // read-only (the console for auditors, ADR 0016 §20): the client it would use, as a viewer - no rights shown, its
    // requests marked; the same server, sign-in and fetch as the page's own client.
    const outer = findRoot(this);
    const own = this.client ?? (outer && !this.hasAttribute('base-url') ? clientOf(outer) : getClient(this.getAttribute('base-url')));
    return this.hasAttribute('read-only') ? own.asViewer() : own;
  }

  connectedCallback(): void {
    if (!this.style.display) this.style.display = 'contents';
  }
}

export function findRoot(from: Node): VetoableRoot | null {
  for (let n = up(from); n; n = up(n)) if (n instanceof Element && n.localName === 'vetoable-root') return n as VetoableRoot;
  return null;
}

/**
 * The client a root names. A root in the page before its class was defined (the module loaded after the markup, eShop
 * trial) is upgraded first; should it still be a plain element, its base-url attribute is read as the root would.
 */
function clientOf(root: VetoableRoot): VetoableClient {
  if (typeof root.resolveClient !== 'function' && customElements.get('vetoable-root')) customElements.upgrade(root);
  return typeof root.resolveClient === 'function' ? root.resolveClient() : getClient(root.getAttribute('base-url'));
}

export abstract class VetoableElement extends LitElement {
  static override properties: PropertyDeclarations = {
    theme: { reflect: true },
    headingLevel: { attribute: 'heading-level', type: Number },
    baseUrl: { attribute: 'base-url' },
    connection: { state: true },
  };

  declare theme: 'light' | 'dark' | undefined;
  /** The level of the window's own heading (2 by default); sub-headings are one below. */
  declare headingLevel: number;
  /** Overrides the root's or the configured base URL for this window only. */
  declare baseUrl: string | undefined;
  declare protected connection: ConnectionState;

  private guarded: GuardedClient | null = null;
  private offConnection: (() => void) | null = null;

  constructor() {
    super();
    this.headingLevel = 2;
    this.connection = 'connecting';
  }

  /** The client, writes behind the gesture guard. Found once, at the first use after connecting. */
  protected get api(): GuardedClient {
    if (!this.guarded) {
      const root = findRoot(this);
      const raw = this.baseUrl ? getClient(this.baseUrl) : root ? clientOf(root) : getClient();
      this.guarded = guardWrites(raw);
    }
    return this.guarded;
  }

  override connectedCallback(): void {
    super.connectedCallback();
    this.guarded = null; // moved under another root: find it again
    this.connection = this.api.connection;
    this.offConnection = this.api.onConnection((s) => (this.connection = s));
  }

  override disconnectedCallback(): void {
    super.disconnectedCallback();
    this.offConnection?.();
    this.offConnection = null;
  }

  protected get level(): number {
    const n = Number(this.headingLevel);
    return Number.isInteger(n) && n >= 1 && n <= 6 ? n : 2;
  }

  protected get subLevel(): number {
    return Math.min(6, this.level + 1);
  }

  /** The nearest lang across shadow roots; English when there is none. */
  protected get locale(): string {
    for (let n: Node | null = this; n; n = up(n)) if (n instanceof Element && n.getAttribute('lang')) return n.getAttribute('lang')!;
    return 'en';
  }

  /** The nearest currency attribute across shadow roots (the host's setting for money without its own); null: none. */
  protected get currency(): string | null {
    for (let n: Node | null = this; n; n = up(n)) if (n instanceof Element && n.getAttribute('currency')) return n.getAttribute('currency')!.toUpperCase();
    return null;
  }

  protected get words(): Words {
    return { t: (k, p) => this.t(k, p), locale: this.locale, currency: this.currency };
  }

  protected t(key: MessageKey, params?: Params): string {
    return msg(this.locale, key, params);
  }

  protected server(text: ServerText): string {
    return serverText(this.locale, text);
  }

  protected emit<T>(name: string, detail: T, cancelable = false): boolean {
    return this.dispatchEvent(new CustomEvent<T>(name, { detail, bubbles: true, composed: true, cancelable }));
  }

  /**
   * A link to a change (or, without one, to a record's history): fires vetoable-open with the detail, cancelable. A host
   * that navigates calls preventDefault; when none did, the change opens here, in <vetoable-change-dialog> next to this
   * window, so a link never does nothing (QA pass 6 P7).
   */
  protected openChange(detail: { changeId: string | null; entity?: string; key?: string }): void {
    if (!this.emit('vetoable-open', detail, true)) return;
    if (!detail.changeId && !(detail.entity && detail.key)) return;
    const d = document.createElement('vetoable-change-dialog') as HTMLElement & { changeId: string | null; entity: string | null; recordKey: string | null };
    d.changeId = detail.changeId;
    d.entity = detail.entity ?? null;
    d.recordKey = detail.key ?? null;
    if (this.theme) d.setAttribute('theme', this.theme);
    if (this.baseUrl) d.setAttribute('base-url', this.baseUrl);
    this.after(d);
  }

  /**
   * What a person reads when a read (a list, a record, the log, runs, agents) fails. A 403 on a read means this was never
   * theirs to see - "This is only available to staff." - not that a decision was overtaken.
   */
  protected readErrorText(e: unknown): string {
    if (e instanceof ApiError && e.status === 403) {
      this.emit('vetoable-error', { code: e.code, status: e.status, traceId: e.traceId });
      return this.t('error.staff-only');
    }
    return this.errorText(e).text;
  }

  /** The server said this person is not staff (GET /meta, cached per page); false when it did not say. */
  protected async notStaff(): Promise<boolean> {
    try {
      const m = await this.api.meta();
      return !!m?.me && !m.me.staff;
    } catch {
      return false;
    }
  }

  /** What a person reads about a failure, by code; the host also gets vetoable-error with the code. */
  protected errorText(e: unknown): { code: string; text: string } {
    if (e instanceof NoGestureError) {
      console.warn('[vetoable]', e.message);
      return { code: e.code, text: this.t('error.gesture-required') };
    }
    if (e instanceof ApiError) {
      const code = e.code;
      const key = `error.${code}` as MessageKey;
      const known = key in KNOWN_ERRORS;
      // The server's words when it gave some; never a status code ("HTTP 422" is the client's stand-in for no title).
      const said = e.problem.detail ?? (/^HTTP \d{3}$/.test(e.problem.title) ? null : e.problem.title);
      const withDetail = key === 'error.refused' || key === 'error.bad-request';
      let text = this.t(known ? (withDetail && !said ? (`${key}.plain` as MessageKey) : key) : 'error.http-error', { detail: said ?? '' });
      if ((e.status >= 500 || !known) && e.traceId) text += ` ${this.t('error.reference', { traceId: e.traceId })}`;
      this.emit('vetoable-error', { code, status: e.status, traceId: e.traceId });
      return { code, text };
    }
    console.error('[vetoable]', e);
    return { code: 'http-error', text: this.t('error.http-error') };
  }
}

const KNOWN_ERRORS: Partial<Record<MessageKey, true>> = {
  'error.version-mismatch': true,
  'error.conflict': true,
  'error.forbidden': true,
  'error.refused': true,
  'error.not-found': true,
  'error.unauthenticated': true,
  'error.csrf-header-missing': true,
  'error.bad-request': true,
  'error.unavailable': true,
  'error.network': true,
  'error.too-many-requests': true,
  'error.server': true,
  'error.http-error': true,
};

export function define(name: string, ctor: CustomElementConstructor): void {
  if (!customElements.get(name)) customElements.define(name, ctor);
}

// The root is defined here, with the base every window imports, so it is defined (and a root already in the page
// upgraded) before any window's class: a window connecting finds its root ready, whatever the order of the script and
// the markup.
define('vetoable-root', VetoableRoot);
