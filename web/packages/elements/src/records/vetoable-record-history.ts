// <vetoable-record-history entity="Order" key="10249">: everything that happened to one record through Vetoable (design
// §2, window 5): its changes newest first, each with what it changes, its audit log, and "Check the log" that verifies
// the change's hash chain on the server. Only what this person may see (the server decides; 404: not theirs to read).
// Re-reads its first page when lists may have changed. Choosing a change fires vetoable-open {changeId}.
import { html, nothing, type PropertyDeclarations, type PropertyValues } from 'lit';
import { ApiError, recordKeyParts, type AuditVerifyResult, type RecordHistoryItem } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { sharedStyles } from '../shared.js';
import { entityWords } from '../change/describe.js';
import '../change/vetoable-change-dialog.js';
import { journal, journalStyles, verifyLine } from '../audit/journal.js';
import { titleOf } from '../change/describe.js';
import { diffTable, formatWhen, statusPill } from '../change/parts.js';
import { diffStyles } from '../change/styles.js';
import { historyStyles } from './styles.js';

export class VetoableRecordHistory extends VetoableElement {
  static override styles = [theme, sharedStyles, diffStyles, journalStyles, historyStyles];

  static override properties: PropertyDeclarations = {
    entity: { reflect: true },
    recordKey: { attribute: 'key', reflect: true },
    limit: { type: Number },
    items: { state: true },
    next: { state: true },
    loading: { state: true },
    loadingMore: { state: true },
    error: { state: true },
    gone: { state: true },
    verifying: { state: true },
    verified: { state: true },
  };

  declare entity: string | null;
  declare recordKey: string | null;
  /** Changes per page, 1-100 (default 20). */
  declare limit: number;
  declare protected items: RecordHistoryItem[];
  declare protected next: string | null;
  declare protected loading: boolean;
  declare protected loadingMore: boolean;
  declare protected error: string | null;
  declare protected gone: boolean;
  declare protected verifying: ReadonlySet<string>;
  declare protected verified: ReadonlyMap<string, AuditVerifyResult | string>;

  private offLists: (() => void) | null = null;
  private generation = 0;

  constructor() {
    super();
    this.entity = null;
    this.recordKey = null;
    this.limit = 20;
    this.items = [];
    this.next = null;
    this.loading = true;
    this.loadingMore = false;
    this.error = null;
    this.gone = false;
    this.verifying = new Set();
    this.verified = new Map();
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
    if (changed.has('entity') || changed.has('recordKey') || changed.has('limit')) void this.refresh(true);
  }

  private get pageSize(): number {
    const n = Math.floor(Number(this.limit));
    return n >= 1 ? Math.min(n, 100) : 20;
  }

  /** Re-read the first page, as many as are shown (a read: no gesture). */
  async refresh(reset = false): Promise<void> {
    const gen = ++this.generation;
    if (reset) {
      this.items = [];
      this.next = null;
      this.loading = true;
      this.verified = new Map();
    }
    if (!this.entity || !this.recordKey) {
      this.loading = false;
      return;
    }
    try {
      const limit = Math.min(100, Math.max(this.pageSize, this.items.length));
      const page = await this.api.recordHistory(this.entity, this.recordKey, { limit });
      if (gen !== this.generation) return;
      this.items = page.items;
      this.next = page.next;
      this.gone = false;
      this.error = null;
    } catch (e) {
      if (gen !== this.generation) return;
      if (e instanceof ApiError && e.status === 404) this.gone = true;
      else this.error = this.readErrorText(e);
    } finally {
      if (gen === this.generation) this.loading = false;
    }
  }

  private async more(): Promise<void> {
    if (!this.next || this.loadingMore || !this.entity || !this.recordKey) return;
    this.loadingMore = true;
    const gen = this.generation;
    try {
      const page = await this.api.recordHistory(this.entity, this.recordKey, { cursor: this.next, limit: this.pageSize });
      if (gen !== this.generation) return;
      const seen = new Set(this.items.map((i) => i.change.id));
      this.items = [...this.items, ...page.items.filter((i) => !seen.has(i.change.id))];
      this.next = page.next;
    } catch (e) {
      this.error = this.readErrorText(e);
    } finally {
      this.loadingMore = false;
    }
  }

  /** Verify one change's chain on the server (a read: no gesture). */
  private async verify(id: string): Promise<void> {
    if (this.verifying.has(id)) return;
    this.verifying = new Set([...this.verifying, id]);
    let result: AuditVerifyResult | string;
    try {
      result = await this.api.verifyAudit(id);
    } catch (e) {
      result = this.readErrorText(e);
    }
    this.verified = new Map([...this.verified, [id, result]]);
    const rest = new Set(this.verifying);
    rest.delete(id);
    this.verifying = rest;
  }

  /** "order line 4": the entity by the label its changes carry (entityLabel), else its name in words (QA pass 7 P9). */
  private get recordName(): string {
    const entity = this.entity ?? '';
    const label = this.items.flatMap((i) => i.change.records).find((r) => r.entity === entity)?.entityLabel;
    return `${entity ? entityWords(entity, label).toLowerCase() : ''} ${recordKeyParts(this.recordKey ?? '').join(' · ')}`.trim();
  }

  private item(i: RecordHistoryItem): unknown {
    const w = this.words;
    const c = i.change;
    const v = this.verified.get(c.id);
    const busy = this.verifying.has(c.id);
    return html`<li class="entry" part="history-item">
      <div class="entry-head">
        <button type="button" class="linkish title" @click=${() => this.openChange({ changeId: c.id })}>
          ${titleOf(w, c, recordKeyParts)}
        </button>
        <span class="meta">
          ${statusPill(w.t, c)} <span>${w.t('asked.by')} <b>${c.author.person}</b></span>
          <time datetime=${c.createdAt}>${formatWhen(c.createdAt)}</time>
        </span>
      </div>
      <details>
        <summary>${w.t('history.diff')}</summary>
        ${diffTable(w, c.records, w.t('history.diff'))}
      </details>
      <div class="journal-head" role="heading" aria-level=${this.subLevel}>${w.t('history.journal')}</div>
      ${journal(w, i.audit, typeof v === 'object' ? v : null)}
      <div class="actions">
        <button type="button" class="btn" part="button" ?disabled=${busy} @click=${() => void this.verify(c.id)}>
          ${busy ? w.t('history.verify.busy') : w.t('history.verify')}
        </button>
      </div>
      ${typeof v === 'object' ? verifyLine(w, v) : typeof v === 'string' ? html`<p class="alert" role="alert">${v}</p>` : nothing}
    </li>`;
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    return html`<section class="history" part="history" aria-labelledby="h" aria-busy=${this.loading ? 'true' : 'false'}>
      <header class="list-head">
        <div id="h" class="list-title" role="heading" aria-level=${this.level}>${t('history.title', { record: this.recordName })}</div>
      </header>
      ${this.gone
        ? html`<p class="empty" role="status">${t('error.not-found')}</p>`
        : this.loading
          ? html`<p class="empty loading">${t('loading')}</p>`
          : html`${this.error ? html`<p class="alert" role="alert">${this.error}</p>` : nothing}
              ${this.items.length === 0 && !this.error
                ? html`<slot name="empty"><p class="empty">${t('history.empty')}</p></slot>`
                : html`<ol class="entries">${this.items.map((i) => this.item(i))}</ol>`}
              ${this.next
                ? html`<div class="more">
                    <button type="button" class="btn" part="button" ?disabled=${this.loadingMore} @click=${() => void this.more()}>
                      ${this.loadingMore ? t('list.more.busy') : t('list.more')}
                    </button>
                  </div>`
                : nothing}`}
    </section>`;
  }
}

define('vetoable-record-history', VetoableRecordHistory);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-record-history': VetoableRecordHistory;
  }
}
