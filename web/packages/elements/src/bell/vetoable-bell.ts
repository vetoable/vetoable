// <vetoable-bell href="/vetoable">: what waits for this person, in a back-office header (ADR 0016 §21). A bell and the
// number of changes waiting for their decision (view=waiting-for-me; "9+" past nine; no number at zero), live through
// the client's lists-changed (the event stream, else polling). A click opens a small popover with the latest five - title
// and age - and "All approvals →" to href (the console's path). A change in it opens as every link to a change does.
// Nothing is drawn for someone who is not staff or when changes are not mapped. A read: it never writes.
// For the person who asks (product map §6): decisions on their own suggestions too - "Marcus rejected your restock: “…”"
// - read from view=mine; what they have seen is kept in this browser (localStorage, per server and person).
import { css, html, nothing, type PropertyDeclarations } from 'lit';
import { recordKeyParts, type Change, type Meta } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { titleOf } from '../change/describe.js';
import { time } from '../shared.js';
import '../change/vetoable-change-dialog.js';

const SHOWN = 5;
const CAP = 9;
/** Decided statuses a person hears about on their own suggestions. */
const DECIDED = ['Approved', 'Applied', 'Rejected', 'Stale', 'Expired', 'Failed'] as const;

export class VetoableBell extends VetoableElement {
  static override properties: PropertyDeclarations = {
    href: {},
    meta: { state: true },
    items: { state: true },
    news: { state: true },
    open: { state: true },
  };

  static override styles = [
    theme,
    css`
      :host {
        display: inline-block;
        position: relative;
        container-type: normal;
      }
      :host([hidden]) {
        display: none;
      }
      .bell {
        position: relative;
        display: inline-grid;
        place-items: center;
        width: var(--_tap);
        height: var(--_tap);
        border: 0;
        border-radius: 50%;
        background: transparent;
        color: var(--_ink);
        cursor: pointer;
      }
      .bell:hover {
        background: var(--_soft);
      }
      .bell svg {
        width: 22px;
        height: 22px;
      }
      .count {
        position: absolute;
        top: 4px;
        right: 2px;
        min-width: 18px;
        height: 18px;
        padding: 0 5px;
        border-radius: var(--_radius-chip);
        background: var(--_accent);
        color: var(--_on-accent);
        font-size: var(--_xs);
        font-weight: 700;
        line-height: 18px;
        text-align: center;
      }
      .pop {
        position: absolute;
        right: 0;
        top: calc(100% + 4px);
        z-index: 10;
        width: min(340px, 92vw);
        padding: 8px;
        border: 1px solid var(--_line);
        border-radius: var(--_radius);
        background: var(--_bg);
        color: var(--_ink);
        box-shadow: var(--_shadow);
      }
      .pop h2 {
        margin: 4px 8px 8px;
        font-size: var(--_sm);
        font-weight: 600;
      }
      ul {
        list-style: none;
        margin: 0;
        padding: 0;
      }
      .row {
        display: flex;
        gap: 8px;
        align-items: baseline;
        width: 100%;
        min-height: var(--_tap);
        padding: 8px;
        border: 0;
        border-radius: var(--_radius-code);
        background: transparent;
        color: inherit;
        text-align: left;
        cursor: pointer;
      }
      .row:hover {
        background: var(--_soft);
      }
      .row .t {
        flex: 1;
        min-width: 0;
        overflow-wrap: break-word;
      }
      .none {
        margin: 8px;
        color: var(--_muted);
        font-size: var(--_sm);
      }
      .dot {
        flex: none;
        width: 8px;
        height: 8px;
        border-radius: 50%;
        background: var(--_accent);
        align-self: center;
      }
      .dot.read {
        background: transparent;
      }
      .all {
        display: block;
        margin: 4px 8px;
        padding: 8px 0 4px;
        border-top: 1px solid var(--_line);
        color: var(--_accent);
        font-weight: 600;
        font-size: var(--_sm);
      }
    `,
  ];

  /** Where "All approvals" goes: the console's path by default. */
  declare href: string;
  /** undefined: not read yet; null: the server has no /meta (404); 'error': it failed - then nothing is drawn. */
  declare protected meta: Meta | null | undefined | 'error';
  declare protected items: Change[];
  /** Decisions on my own suggestions, newest first. */
  declare protected news: Change[];
  declare protected open: boolean;
  /** What this person has seen, by id and version (this browser). */
  private seen = new Set<string>();
  private offLists: (() => void) | null = null;
  private readonly outside = (e: Event) => {
    if (this.open && !e.composedPath().includes(this)) this.close(false);
  };

  constructor() {
    super();
    this.href = '/vetoable';
    this.meta = undefined;
    this.items = [];
    this.news = [];
    this.open = false;
  }

  override connectedCallback(): void {
    super.connectedCallback();
    void this.start();
    document.addEventListener('pointerdown', this.outside);
  }

  override disconnectedCallback(): void {
    super.disconnectedCallback();
    this.offLists?.();
    this.offLists = null;
    document.removeEventListener('pointerdown', this.outside);
  }

  /** Staff and changes mapped: count and follow; otherwise draw nothing. */
  private async start(): Promise<void> {
    this.meta = await this.api.meta().catch(() => 'error' as const);
    if (!this.shown) return;
    await this.refresh();
    this.offLists ??= this.api.onListsChanged(() => void this.refresh());
  }

  private get shown(): boolean {
    const m = this.meta;
    if (m === undefined || m === 'error') return false; // not read yet, or /meta failed: draw nothing
    if (m === null) return true; // a server without /meta (404): the list answers for it
    return !!m.me?.staff && m.features.changes !== false;
  }

  /** The waiting list as a count (and the latest few for the popover), and decisions on my own suggestions; reads. */
  async refresh(): Promise<void> {
    this.seen = this.readSeen();
    try {
      this.items = (await this.api.listChangeSets({ view: 'waiting-for-me', limit: CAP + 1 })).items;
    } catch {
      // keep what is shown; the next event or poll tries again
    }
    try {
      this.news = (await this.api.listChangeSets({ view: 'mine', status: [...DECIDED], limit: SHOWN })).items;
    } catch {
      // a server that does not list mine: the waiting count alone
    }
  }

  private get seenKey(): string {
    const me = this.meta && this.meta !== 'error' ? (this.meta.me?.id ?? '') : '';
    return `vetoable-bell-seen:${this.api.baseUrl}:${me}`;
  }

  private readSeen(): Set<string> {
    try {
      return new Set(JSON.parse(localStorage.getItem(this.seenKey) ?? '[]') as string[]);
    } catch {
      return new Set();
    }
  }

  private static mark(c: Change): string {
    return `${c.id}:${c.version}`;
  }

  private get unread(): Change[] {
    return this.news.filter((c) => !this.seen.has(VetoableBell.mark(c)));
  }

  /** Opening the bell reads the news: kept in this browser (newest 50). */
  private markRead(): void {
    if (this.unread.length === 0) return;
    const next = [...this.news.map(VetoableBell.mark), ...this.seen].slice(0, 50);
    try {
      localStorage.setItem(this.seenKey, JSON.stringify(next));
    } catch {
      /* storage off: they show again next time */
    }
  }

  /** "Marcus rejected your restock: “too many”", in people's words from the decision and the action's label. */
  private newsLine(c: Change): string {
    const t = this.t.bind(this);
    const what = (c.actionLabel ?? titleOf(this.words, c, recordKeyParts)).toLowerCase();
    const last = [...c.decisions].reverse()[0];
    const by = last?.by ?? '';
    switch (c.status) {
      case 'rejected':
        return last?.reason ? t('bell.mine.rejected.why', { by, what, reason: last.reason }) : t('bell.mine.rejected', { by, what });
      case 'applied':
        return t('bell.mine.applied', { by, what });
      case 'approved':
        return t('bell.mine.approved', { by, what });
      case 'stale':
        return t('bell.mine.stale', { what });
      case 'expired':
        return t('bell.mine.expired', { what });
      default:
        return t('bell.mine.failed', { what });
    }
  }

  private toggle(): void {
    this.open ? this.close(true) : this.show();
  }

  private show(): void {
    this.open = true;
    this.markRead();
    void this.updateComplete.then(() => this.renderRoot.querySelector<HTMLElement>('.pop .row, .pop .all')?.focus());
  }

  private close(focus: boolean): void {
    this.open = false;
    if (focus) void this.updateComplete.then(() => this.renderRoot.querySelector<HTMLElement>('.bell')?.focus());
  }

  private key(e: KeyboardEvent): void {
    if (e.key === 'Escape' && this.open) {
      e.preventDefault();
      this.close(true);
    }
  }

  protected override updated(): void {
    this.toggleAttribute('hidden', !this.shown);
  }

  protected override render(): unknown {
    if (!this.shown) return nothing;
    const t = this.t.bind(this);
    const waiting = this.items.length;
    const fresh = this.unread;
    const n = waiting + fresh.length;
    const waits = waiting === 0 ? null : t(waiting === 1 ? 'list.count.waiting-for-me.one' : 'list.count.waiting-for-me.many', { n: waiting > CAP ? `${CAP}+` : waiting });
    const heard = fresh.length === 0 ? null : t(fresh.length === 1 ? 'bell.mine.new.one' : 'bell.mine.new.many', { n: fresh.length });
    const label = [waits, heard].filter(Boolean).join('; ') || t('bell.none');
    return html`<span @keydown=${(e: KeyboardEvent) => this.key(e)}>
      <button type="button" class="bell" part="bell" aria-label=${label} aria-expanded=${this.open ? 'true' : 'false'} aria-haspopup="dialog" @click=${() => this.toggle()}>
        <svg viewBox="0 0 24 24" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M6 16V11a6 6 0 0 1 12 0v5l1.5 2h-15z" />
          <path d="M10 20a2 2 0 0 0 4 0" />
        </svg>
        ${n > 0 ? html`<span class="count" part="count" aria-hidden="true">${n > CAP ? `${CAP}+` : n}</span>` : nothing}
      </button>
      ${this.open
        ? html`<div class="pop" part="popover" role="dialog" aria-label=${t('bell.title')}>
            <h2>${t('bell.title')}</h2>
            ${waiting === 0
              ? html`<p class="none">${t('bell.none')}</p>`
              : html`<ul>
                  ${this.items.slice(0, SHOWN).map(
                    (c) => html`<li>
                      <button type="button" class="row" part="bell-item" @click=${() => this.choose(c.id)}>
                        <span class="t">${titleOf(this.words, c, recordKeyParts)}</span>${time(c.createdAt, true)}
                      </button>
                    </li>`,
                  )}
                </ul>`}
            ${this.news.length > 0
              ? html`<h2>${t('bell.mine.title')}</h2>
                  <ul>
                    ${this.news.map(
                      (c) => html`<li>
                        <button type="button" class="row" part="bell-news" data-read=${this.seen.has(VetoableBell.mark(c)) ? 'yes' : 'no'} @click=${() => this.choose(c.id)}>
                          <span class=${this.seen.has(VetoableBell.mark(c)) ? 'dot read' : 'dot'} aria-hidden="true"></span>
                          <span class="t">${this.newsLine(c)}</span>
                        </button>
                      </li>`,
                    )}
                  </ul>`
              : nothing}
            <a class="all" part="all" href=${this.href}>${t('bell.all')} →</a>
          </div>`
        : nothing}
    </span>`;
  }

  private choose(id: string): void {
    this.close(false);
    this.openChange({ changeId: id });
  }
}

define('vetoable-bell', VetoableBell);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-bell': VetoableBell;
  }
}
