// <vetoable-agent-runs mine agent="agent:assistant" change-set="…">: the assistant's runs this person may see, newest first
// (design §2, window 6): their own runs, or every run for an agent operator. With detail="inline" (the default) the chosen
// run opens next to the list. Choosing one fires vetoable-open-run {runId} (cancelable: a host that navigates calls
// preventDefault). Re-reads its first page when lists may have changed.
import { html, nothing, type PropertyDeclarations, type PropertyValues } from 'lit';
import type { AgentRunSummary } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { formatWhen } from '../change/parts.js';
import { runWho } from './steps.js';
import { runsListStyles } from './styles.js';
import './vetoable-agent-run.js';

export class VetoableAgentRuns extends VetoableElement {
  static override styles = [theme, runsListStyles];

  static override properties: PropertyDeclarations = {
    mine: { type: Boolean, reflect: true },
    agent: { reflect: true },
    changeSet: { attribute: 'change-set', reflect: true },
    limit: { type: Number },
    detail: { reflect: true },
    selected: { reflect: true },
    items: { state: true },
    next: { state: true },
    loading: { state: true },
    loadingMore: { state: true },
    error: { state: true },
  };

  /** Only the runs that acted for me. */
  declare mine: boolean;
  declare agent: string | null;
  /** Only the run that proposed this change. */
  declare changeSet: string | null;
  declare limit: number;
  declare detail: 'inline' | 'none';
  declare selected: string | null;
  declare protected items: AgentRunSummary[];
  declare protected next: string | null;
  declare protected loading: boolean;
  declare protected loadingMore: boolean;
  declare protected error: string | null;

  private offLists: (() => void) | null = null;
  private generation = 0;

  constructor() {
    super();
    this.mine = false;
    this.agent = null;
    this.changeSet = null;
    this.limit = 20;
    this.detail = 'inline';
    this.selected = null;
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
    if (changed.has('mine') || changed.has('agent') || changed.has('changeSet') || changed.has('limit')) void this.refresh(true);
  }

  private query(cursor?: string | null) {
    const n = Math.floor(Number(this.limit));
    const limit = n >= 1 ? Math.min(n, 100) : 20;
    return { mine: this.mine || undefined, agent: this.agent ?? undefined, changeSet: this.changeSet ?? undefined, cursor, limit };
  }

  /** Re-read the first page (a read: no gesture). */
  async refresh(reset = false): Promise<void> {
    const gen = ++this.generation;
    if (reset) {
      this.loading = true;
      this.items = [];
      this.next = null;
    }
    try {
      const page = await this.api.listAgentRuns(this.query());
      if (gen !== this.generation) return;
      this.items = page.items;
      this.next = page.next;
      this.error = null;
      if (this.detail === 'inline' && !this.selected && page.items[0]) this.selected = page.items[0].id;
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
      const page = await this.api.listAgentRuns(this.query(this.next));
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

  private choose(id: string): void {
    if (!this.emit('vetoable-open-run', { runId: id }, true) || this.detail !== 'inline') return;
    this.selected = id;
  }

  private item(r: AgentRunSummary): unknown {
    const w = this.words;
    const t = w.t;
    return html`<li>
      <button type="button" class="item" part="item" aria-current=${this.selected === r.id ? 'true' : 'false'} @click=${() => this.choose(r.id)}>
        <span class="item-stage spark" aria-hidden="true">✦</span>
        <span class="item-main">
          <span class="item-title">${runWho(w, r)}</span>
          ${r.lastStep ? html`<span class="item-summary">${r.lastStep}</span>` : nothing}
          <span class="item-meta">
            <span>${t(r.kind === 'trigger' ? 'runs.kind.trigger' : 'runs.kind.chat')}</span>
            <span>${t(r.steps === 1 ? 'runs.steps.one' : 'runs.steps.many', { n: r.steps })}</span>
            ${r.proposed.length > 0 ? html`<span>${t(r.proposed.length === 1 ? 'runs.proposed.one' : 'runs.proposed.many', { n: r.proposed.length })}</span>` : nothing}
          </span>
        </span>
        <span class="item-side"><time class="time" datetime=${r.startedAt} title=${formatWhen(r.startedAt)}>${formatWhen(r.startedAt)}</time></span>
      </button>
    </li>`;
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    const n = this.items.length;
    const count = t(n === 1 ? 'runs.count.one' : 'runs.count.many', { n });
    const inline = this.detail === 'inline';
    return html`<div class=${inline ? 'wrap inline' : 'wrap'}>
      <section class="list" part="list" aria-labelledby="h" aria-busy=${this.loading ? 'true' : 'false'}>
        <header class="list-head">
          <div id="h" class="list-title" role="heading" aria-level=${this.level}>${t(this.mine ? 'runs.title.mine' : 'runs.title')}</div>
          ${this.loading ? nothing : html`<p class="count" role="status">${this.next ? t('runs.count.more', { count }) : count}</p>`}
        </header>
        ${this.error ? html`<p class="alert" role="alert">${this.error}</p>` : nothing}
        ${this.loading
          ? html`<p class="empty loading">${t('loading')}</p>`
          : n === 0 && !this.error
            ? html`<slot name="empty"><p class="empty">${t('runs.empty')}</p></slot>`
            : html`<ul aria-label=${t('runs.title')}>${this.items.map((r) => this.item(r))}</ul>`}
        ${this.next
          ? html`<div class="more">
              <button type="button" class="btn" part="button" ?disabled=${this.loadingMore} @click=${() => void this.more()}>
                ${this.loadingMore ? t('list.more.busy') : t('list.more')}
              </button>
            </div>`
          : nothing}
      </section>
      ${inline && this.selected
        ? html`<vetoable-agent-run
            exportparts="run,title,step,step-user,step-assistant,raw,run-change,status,button"
            run-id=${this.selected}
            heading-level=${this.level}
            theme=${this.theme ?? nothing}
            base-url=${this.baseUrl ?? nothing}
          ></vetoable-agent-run>`
        : nothing}
    </div>`;
  }
}

define('vetoable-agent-runs', VetoableAgentRuns);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-agent-runs': VetoableAgentRuns;
  }
}
