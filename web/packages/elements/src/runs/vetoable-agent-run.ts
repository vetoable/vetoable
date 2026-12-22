// <vetoable-agent-run run-id="…">: one run of the assistant, step by step, exactly as the agent saw it (design §2,
// window 6). Its subject or an agent operator sees it; anyone else gets "not yours to see". The changes it asked for are
// read with this person's rights and stay current (a card's status changes here too); choosing one fires
// vetoable-open {changeId}. Re-reads when lists may have changed, while its steps fit one page.
import { html, nothing, type PropertyDeclarations, type PropertyValues } from 'lit';
import { ApiError, type AgentRunStep, type AgentRunSummary, type Change } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import '../change/vetoable-change-dialog.js';
import { formatWhen } from '../change/parts.js';
import { item, runWho, timeline, type Proposal } from './steps.js';
import { emptyState, sharedStyles } from '../shared.js';
import { runStyles } from './styles.js';

const PAGE = 50;

export class VetoableAgentRun extends VetoableElement {
  static override styles = [theme, sharedStyles, runStyles];

  static override properties: PropertyDeclarations = {
    runId: { attribute: 'run-id', reflect: true },
    run: { state: true },
    steps: { state: true },
    next: { state: true },
    loading: { state: true },
    loadingMore: { state: true },
    error: { state: true },
    gone: { state: true },
    proposals: { state: true },
  };

  declare runId: string | null;
  declare protected run: AgentRunSummary | null;
  declare protected steps: AgentRunStep[];
  declare protected next: string | null;
  declare protected loading: boolean;
  declare protected loadingMore: boolean;
  declare protected error: string | null;
  declare protected gone: boolean;
  declare protected proposals: ReadonlyMap<string, Proposal>;

  private offLists: (() => void) | null = null;
  private readonly unwatch = new Map<string, () => void>();
  private generation = 0;

  constructor() {
    super();
    this.runId = null;
    this.run = null;
    this.steps = [];
    this.next = null;
    this.loading = true;
    this.loadingMore = false;
    this.error = null;
    this.gone = false;
    this.proposals = new Map();
  }

  override connectedCallback(): void {
    super.connectedCallback();
    this.offLists = this.api.onListsChanged(() => {
      if (!this.next) void this.load(false);
    });
  }

  override disconnectedCallback(): void {
    super.disconnectedCallback();
    this.offLists?.();
    this.offLists = null;
    this.stopWatching();
  }

  protected override willUpdate(changed: PropertyValues<this>): void {
    if (changed.has('runId')) {
      this.stopWatching();
      void this.load(true);
    }
  }

  /** Read the run's first page of steps (a read: no gesture). */
  async load(reset = true): Promise<void> {
    const gen = ++this.generation;
    if (reset) {
      this.run = null;
      this.steps = [];
      this.next = null;
      this.loading = true;
      this.gone = false;
    }
    if (!this.runId) {
      this.loading = false;
      return;
    }
    try {
      const r = await this.api.getAgentRun(this.runId, { limit: PAGE });
      if (gen !== this.generation) return;
      this.run = r.run;
      this.steps = r.steps;
      this.next = r.next;
      this.error = null;
      this.follow();
    } catch (e) {
      if (gen !== this.generation) return;
      if (e instanceof ApiError && e.status === 404) this.gone = true;
      else this.error = this.readErrorText(e);
    } finally {
      if (gen === this.generation) this.loading = false;
    }
  }

  private async more(): Promise<void> {
    if (!this.next || !this.runId || this.loadingMore) return;
    this.loadingMore = true;
    const gen = this.generation;
    try {
      const r = await this.api.getAgentRun(this.runId, { cursor: this.next, limit: PAGE });
      if (gen !== this.generation) return;
      const seen = new Set(this.steps.map((s) => s.index));
      this.steps = [...this.steps, ...r.steps.filter((s) => !seen.has(s.index))];
      this.next = r.next;
      this.follow();
    } catch (e) {
      this.error = this.readErrorText(e);
    } finally {
      this.loadingMore = false;
    }
  }

  /** Read and keep current every change the shown steps asked for. */
  private follow(): void {
    const ids = new Set(this.steps.map((s) => s.changeSetId).filter((x): x is string => !!x));
    for (const id of ids) {
      if (this.unwatch.has(id)) continue;
      const set = (p: Proposal) => (this.proposals = new Map([...this.proposals, [id, p]]));
      const held = this.api.changes.get(id);
      set(held ?? 'loading');
      this.unwatch.set(id, this.api.watch(id, (c: Change | null) => set(c ?? 'hidden')));
      if (!held) void this.api.getChangeSet(id).catch(() => set('hidden'));
    }
  }

  private stopWatching(): void {
    for (const off of this.unwatch.values()) off();
    this.unwatch.clear();
    this.proposals = new Map();
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    const w = this.words;
    const run = this.run;
    if (!this.runId) return html`<div class="run" part="run"><p class="empty">${t('runs.pick')}</p></div>`;
    if (this.gone) return html`<div class="run" part="run"><p class="empty" role="status">${t('run.gone')}</p></div>`;
    if (!run)
      return html`<div class="run" part="run" aria-busy=${this.loading ? 'true' : 'false'}>
        ${this.error ? html`<p class="alert" role="alert">${this.error}</p>` : html`<p class="empty">${t('loading')}</p>`}
      </div>`;
    const ctx = { w, run, proposal: (id: string) => this.proposals.get(id) ?? 'loading', open: (id: string) => this.openChange({ changeId: id }) };
    return html`<article class="run" part="run" aria-labelledby="h">
      <header class="head">
        <p class="eyebrow">${t(run.kind === 'trigger' ? 'runs.kind.trigger' : 'runs.kind.chat')}</p>
        <div id="h" class="title" part="title" role="heading" aria-level=${this.level}>${runWho(w, run)}</div>
        <p class="meta">
          <span>${t('run.started', { when: formatWhen(run.startedAt) })}</span>
          <span>${t(run.steps === 1 ? 'runs.steps.one' : 'runs.steps.many', { n: run.steps })}</span>
        </p>
      </header>
      ${this.error ? html`<p class="alert" role="alert">${this.error}</p>` : nothing}
      ${this.steps.length === 0
        ? emptyState('run', t('run.empty'), t('run.empty.line'))
        : html`<ol class="steps tl">${timeline(this.steps).map((i) => item(ctx, i))}</ol>`}
      ${this.next
        ? html`<div class="more">
            <button type="button" class="btn" part="button" ?disabled=${this.loadingMore} @click=${() => void this.more()}>
              ${this.loadingMore ? t('run.more.busy') : t('run.more')}
            </button>
          </div>`
        : nothing}
    </article>`;
  }
}

define('vetoable-agent-run', VetoableAgentRun);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-agent-run': VetoableAgentRun;
  }
}
