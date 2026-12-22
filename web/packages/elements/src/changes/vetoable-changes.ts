// <vetoable-changes view="all|waiting-for-me|mine">: the one list of changes, written once (design §2). Pages by cursor
// ("Show more"), re-reads its first page when the client says lists may have changed (an event, a poll, a decision). With
// detail="inline" it is master-detail: the list, and the chosen change's card next to it (stacked on a narrow container).
// Choosing a change fires vetoable-open {changeId} (cancelable: a host that navigates calls preventDefault and the list
// does not open it inline). <vetoable-inbox> is this list with view="waiting-for-me" and detail="inline".
import { html, nothing, type PropertyDeclarations, type PropertyValues } from 'lit';
import type { Change, ChangesView, ServerStatus } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { emptyState, sharedStyles } from '../shared.js';
import { listItem } from './item.js';
import { listStyles } from './styles.js';
import type { MessageKey } from '../messages.js';
import '../change/vetoable-change.js';

const VIEWS: readonly ChangesView[] = ['all', 'waiting-for-me', 'mine'];
const MAX_LIMIT = 100;

/** Every status a change can have (the spec's enum): what "mine" asks for when the host does not say. */
const EVERY_STATUS: readonly ServerStatus[] = ['Pending', 'Approved', 'Applied', 'Rejected', 'Withdrawn', 'Expired', 'Stale', 'Failed', 'Reverted'];

export class VetoableChanges extends VetoableElement {
  static override styles = [theme, sharedStyles, listStyles];

  static override properties: PropertyDeclarations = {
    view: { reflect: true },
    status: {},
    limit: { type: Number },
    detail: { reflect: true },
    selected: { reflect: true },
    opened: { state: true },
    items: { state: true },
    next: { state: true },
    loading: { state: true },
    loadingMore: { state: true },
    error: { state: true },
  };

  /** all (default) · waiting-for-me · mine. */
  declare view: ChangesView;
  /** Comma-separated server statuses (not with waiting-for-me). */
  declare status: string | null;
  /** Page size, 1-100 (default 20). */
  declare limit: number;
  /** "inline": show the chosen change next to the list; "none": only fire vetoable-open. */
  declare detail: 'inline' | 'none';
  /** The chosen change's id. */
  declare selected: string | null;
  /** A person chose a change (not the first one opened for them): on a narrow screen the list gives way to it. */
  declare protected opened: boolean;
  declare protected items: Change[];
  declare protected next: string | null;
  declare protected loading: boolean;
  declare protected loadingMore: boolean;
  declare protected error: string | null;
  /** Nothing waits for me, but this many of my own suggestions wait for others (the asker's empty state). */
  declare protected mineWaiting: number;

  private offLists: (() => void) | null = null;
  private generation = 0;

  constructor() {
    super();
    this.view = 'all';
    this.status = null;
    this.mineWaiting = 0;
    this.limit = 20;
    this.detail = 'none';
    this.selected = null;
    this.opened = false;
    this.items = [];
    this.next = null;
    this.loading = true;
    this.loadingMore = false;
    this.error = null;
  }

  override connectedCallback(): void {
    super.connectedCallback();
    this.offLists = this.api.onListsChanged(() => void this.refresh());
  }

  override disconnectedCallback(): void {
    super.disconnectedCallback();
    this.offLists?.();
    this.offLists = null;
  }

  protected override willUpdate(changed: PropertyValues<this>): void {
    if (changed.has('view') || changed.has('status') || changed.has('limit')) void this.refresh(true);
  }

  private get safeView(): ChangesView {
    return VIEWS.includes(this.view) ? this.view : 'all';
  }

  private get pageSize(): number {
    const n = Math.floor(Number(this.limit));
    return n >= 1 ? Math.min(n, MAX_LIMIT) : 20;
  }

  /** Re-read the first page (as many as are shown, up to 100). A read: no gesture. */
  async refresh(reset = false): Promise<void> {
    const gen = ++this.generation;
    if (reset) {
      this.loading = true;
      this.items = [];
      this.next = null;
    }
    this.error = null;
    try {
      const statuses = this.statuses;
      const limit = Math.min(MAX_LIMIT, Math.max(this.pageSize, reset ? 0 : this.items.length));
      const page = await this.api.listChangeSets({ view: this.safeView, status: statuses, limit });
      if (gen !== this.generation) return;
      this.items = page.items;
      this.next = page.next;
      this.autoSelect();
      // Nothing to decide: does the person have suggestions of their own waiting? Then the empty state says so.
      if (this.safeView === 'waiting-for-me' && page.items.length === 0) {
        const mine = await this.api.listChangeSets({ view: 'mine', status: ['Pending'], limit: 20 }).catch(() => null);
        if (gen === this.generation) this.mineWaiting = mine?.items.length ?? 0;
      } else this.mineWaiting = 0;
    } catch (e) {
      if (gen === this.generation) this.error = this.readErrorText(e);
    } finally {
      if (gen === this.generation) this.loading = false;
    }
  }

  private async more(): Promise<void> {
    if (!this.next || this.loadingMore) return;
    this.loadingMore = true;
    const gen = this.generation;
    try {
      const page = await this.api.listChangeSets({ view: this.safeView, status: this.statuses, limit: this.pageSize, cursor: this.next });
      if (gen !== this.generation) return;
      const seen = new Set(this.items.map((i) => i.id));
      this.items = [...this.items, ...page.items.filter((i) => !seen.has(i.id))];
      this.next = page.next;
    } catch (e) {
      this.error = this.readErrorText(e);
    } finally {
      this.loadingMore = false;
    }
  }

  /** Inline detail opens the first change when none is chosen. The chosen one stays, with its result, after it leaves the list. */
  private autoSelect(): void {
    if (this.detail === 'inline' && !this.selected && this.items[0]) this.selected = this.items[0].id;
  }

  /** J and K move between the rows (Enter on a row opens it, as its click); never while typing, never with Ctrl/Alt/Cmd. */
  private move(e: KeyboardEvent): void {
    if (e.ctrlKey || e.altKey || e.metaKey) return;
    const key = e.key.toLowerCase();
    if (key !== 'j' && key !== 'k') return;
    const rows = [...this.renderRoot.querySelectorAll<HTMLButtonElement>('ul .item')];
    const at = rows.indexOf(e.composedPath()[0] as HTMLButtonElement);
    if (at < 0) return;
    e.preventDefault();
    rows[Math.max(0, Math.min(rows.length - 1, at + (key === 'j' ? 1 : -1)))]!.focus();
  }

  private choose(id: string): void {
    const go = this.emit('vetoable-open', { changeId: id }, true);
    if (!go || this.detail !== 'inline') return;
    this.selected = id;
    this.opened = true;
    // On a narrow screen the card replaces the list: its Back link takes the focus.
    void this.updateComplete.then(() => {
      const back = this.renderRoot.querySelector<HTMLElement>('.back');
      if (back && getComputedStyle(back).display !== 'none') back.focus();
    });
  }

  /** Back to the list (a narrow screen's drill-in): the chosen row keeps the focus. */
  private back(): void {
    this.opened = false;
    void this.updateComplete.then(() => {
      const rows = [...this.renderRoot.querySelectorAll<HTMLButtonElement>('ul .item')];
      (rows.find((r) => r.getAttribute('aria-current') === 'true') ?? rows[0])?.focus();
    });
  }

  /**
   * The statuses asked for: the host's; else the server's default (open ones), except "mine", which is every request this
   * person made, decided ones too - so it never says "none" to someone whose requests were decided (QA pass 6 P8).
   */
  private get statuses(): ServerStatus[] {
    const asked = (this.status ?? '').split(',').map((s) => s.trim()).filter(Boolean) as ServerStatus[];
    return asked.length === 0 && this.safeView === 'mine' ? [...EVERY_STATUS] : asked;
  }

  private countLine(): string {
    const n = this.items.length;
    const mine = this.safeView === 'waiting-for-me';
    const key = (mine ? (n === 1 ? 'list.count.waiting-for-me.one' : 'list.count.waiting-for-me.many') : n === 1 ? 'list.count.one' : 'list.count.many') as MessageKey;
    const count = this.t(key, { n });
    return this.next ? this.t('list.count.more', { count }) : count;
  }

  private renderList(): unknown {
    const t = this.t.bind(this);
    const view = this.safeView;
    return html`<section class="list" part="list" aria-labelledby="list-title" aria-busy=${this.loading ? 'true' : 'false'}>
      <header class="list-head">
        <div id="list-title" class="list-title" role="heading" aria-level=${this.level}>${t(`list.title.${view}` as MessageKey)}</div>
        ${this.loading ? nothing : html`<p class="count" role="status">${this.countLine()}</p>`}
      </header>
      ${this.error ? html`<p class="alert" role="alert">${this.error}</p>` : nothing}
      ${this.loading
        ? html`<p class="empty loading">${t('loading')}</p>`
        : this.items.length === 0 && !this.error
          ? html`<slot name="empty"
              >${view === 'waiting-for-me' && this.mineWaiting > 0
                ? html`<div class="empty-mine" part="empty-mine">
                    ${emptyState('inbox', t('list.empty.waiting-for-me.asker'), t(this.mineWaiting === 1 ? 'list.empty.mine-waiting.one' : 'list.empty.mine-waiting.many', { n: this.mineWaiting }))}
                    <button type="button" class="linkish" part="to-mine" @click=${() => this.emit('vetoable-open-mine', {}, true)}>${t('list.to-mine')} →</button>
                  </div>`
                : view === 'waiting-for-me'
                ? emptyState('inbox', t('list.empty.waiting-for-me'), t('list.empty.waiting-for-me.line'))
                : html`<p class="empty">${t(view === 'mine' && this.status ? 'list.empty.mine.filtered' : (`list.empty.${view}` as MessageKey))}</p>`}</slot
            >`
          : html`<ul aria-label=${t('list.label')} @keydown=${(e: KeyboardEvent) => this.move(e)}>
              ${this.items.map(
                (c) => html`<li>${listItem(this.words, c, this.selected === c.id, () => this.choose(c.id))}</li>`,
              )}
            </ul>`}
      ${this.next
        ? html`<div class="more">
            <button type="button" class="btn" part="button" ?disabled=${this.loadingMore} @click=${() => void this.more()}>
              ${this.loadingMore ? t('list.more.busy') : t('list.more')}
            </button>
          </div>`
        : nothing}
    </section>`;
  }

  protected override render(): unknown {
    const inline = this.detail === 'inline';
    return html`<div class=${inline ? 'wrap inline' : 'wrap'} data-open=${inline && this.opened ? 'yes' : nothing}>
      ${this.renderList()}
      ${inline
        ? this.selected
          ? html`<div class="detail">
            <button type="button" class="linkish back" part="back" @click=${() => this.back()}>← ${this.t('list.back')}</button>
            <vetoable-change
              exportparts="card,title,status,diff,diff-row,before,after,now,effects,actions,button,button-primary,reason,why,decisions"
              change-id=${this.selected}
              heading-level=${this.level}
              theme=${this.theme ?? nothing}
              base-url=${this.baseUrl ?? nothing}
            ></vetoable-change></div>`
          : this.loading || this.items.length === 0
            ? nothing
            : html`<p class="pick">${this.t('list.pick')}</p>`
        : nothing}
    </div>`;
  }
}

/** <vetoable-inbox>: what waits for me, with the card next to the list. */
export class VetoableInbox extends VetoableChanges {
  constructor() {
    super();
    this.view = 'waiting-for-me';
    this.detail = 'inline';
  }
}

define('vetoable-changes', VetoableChanges);
define('vetoable-inbox', VetoableInbox);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-changes': VetoableChanges;
    'vetoable-inbox': VetoableInbox;
  }
}
