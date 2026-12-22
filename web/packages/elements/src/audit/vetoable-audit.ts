// <vetoable-audit>: the audit log for compliance (design §2, window 7). Search by change, record, person and dates (the
// server lets auditors search everything; anyone else only one change they may see), check the hash chain of the whole
// log or of one change, and export the log as JSON lines - streamed to a file where the browser can, and said plainly
// when it is not complete. Follows the event stream like the other windows: when lists may have changed (an event, a
// resync, a poll, a decision) it re-reads what it shows, quietly. Everything here is a read: the windows never change the log.
import { html, nothing, type PropertyDeclarations } from 'lit';
import { ApiError, type AuditEntry, type AuditExport, type AuditQuery, type AuditVerifyResult } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { sharedStyles } from '../shared.js';
import '../change/vetoable-change-dialog.js';
import type { MessageKey } from '../messages.js';
import { chooseTarget } from './export-file.js';
import { journal, journalStyles, verifyLine } from './journal.js';
import { auditStyles } from './styles.js';

interface Outcome {
  kind: 'ok' | 'warn' | 'bad';
  text: string;
}

/** "2026-12-09" (a date input, the reader's day) → the instant that day starts; inclusive "to" → the next day's start. */
export function dayStart(day: string, plusDays = 0): string | undefined {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(day)) return undefined;
  const d = new Date(`${day}T00:00:00`);
  d.setDate(d.getDate() + plusDays);
  return d.toISOString();
}

export class VetoableAudit extends VetoableElement {
  static override styles = [theme, sharedStyles, journalStyles, auditStyles];

  static override properties: PropertyDeclarations = {
    changeSet: { attribute: 'change-set', reflect: true },
    limit: { type: Number },
    query: { state: true },
    items: { state: true },
    next: { state: true },
    loading: { state: true },
    error: { state: true },
    forbidden: { state: true },
    verifying: { state: true },
    verified: { state: true },
    exporting: { state: true },
    exported: { state: true },
    staffOnly: { state: true },
  };

  /** Open with this change's entries (anyone who may see it). */
  declare changeSet: string | null;
  /** Entries per page, 1-500 (default 100). */
  declare limit: number;
  declare protected query: AuditQuery;
  declare protected items: AuditEntry[];
  declare protected next: string | null;
  declare protected loading: boolean;
  declare protected error: string | null;
  declare protected forbidden: boolean;
  declare protected verifying: boolean;
  declare protected verified: AuditVerifyResult | string | null;
  declare protected exporting: number | null;
  declare protected exported: Outcome | null;
  /** The server says this person is not staff: nothing here is theirs (shown instead of the auditor's note). */
  declare protected staffOnly: boolean;

  private generation = 0;
  private offLists: (() => void) | null = null;

  constructor() {
    super();
    this.changeSet = null;
    this.limit = 100;
    this.query = {};
    this.items = [];
    this.next = null;
    this.loading = false;
    this.error = null;
    this.forbidden = false;
    this.verifying = false;
    this.verified = null;
    this.exporting = null;
    this.exported = null;
    this.staffOnly = false;
  }

  override connectedCallback(): void {
    super.connectedCallback();
    void this.search(this.changeSet ? { changeSet: this.changeSet } : {});
    this.offLists = this.api.onListsChanged(() => void this.follow());
  }

  override disconnectedCallback(): void {
    super.disconnectedCallback();
    this.offLists?.();
    this.offLists = null;
  }

  /**
   * Live (QA pass 6 P6): the same search again, as many entries as are shown, without a loading state. A failure keeps
   * what is shown (the next event tries again); a log that grew is no longer the one that was checked.
   */
  private async follow(): Promise<void> {
    if (this.loading || this.forbidden || this.staffOnly) return;
    const gen = this.generation;
    try {
      const page = await this.api.listAudit({ ...this.query, limit: Math.min(500, Math.max(this.pageSize, this.items.length)) });
      if (gen !== this.generation || this.loading) return;
      const before = this.items.map((i) => i.seq).join(',');
      if (page.items.map((i) => i.seq).join(',') === before) return;
      this.items = page.items;
      this.next = page.next;
      this.verified = null;
    } catch {
      // quiet: what is shown stays
    }
  }

  private get pageSize(): number {
    const n = Math.floor(Number(this.limit));
    return n >= 1 ? Math.min(n, 500) : 100;
  }

  /** A read; a form submit or the first look. */
  async search(q: AuditQuery): Promise<void> {
    const gen = ++this.generation;
    this.query = q;
    this.loading = true;
    this.error = null;
    this.forbidden = false;
    this.verified = null;
    try {
      const page = await this.api.listAudit({ ...q, limit: this.pageSize });
      if (gen !== this.generation) return;
      this.items = page.items;
      this.next = page.next;
    } catch (e) {
      if (gen !== this.generation) return;
      this.items = [];
      this.next = null;
      if (e instanceof ApiError && e.status === 403) {
        if (await this.notStaff()) this.staffOnly = true;
        else this.forbidden = true;
      } else this.error = this.readErrorText(e);
    } finally {
      if (gen === this.generation) this.loading = false;
    }
  }

  /** "/" puts the cursor in the search (spec §4), unless typing already; no writes here. */
  private slash(e: KeyboardEvent): void {
    if (e.key !== '/' || e.ctrlKey || e.altKey || e.metaKey) return;
    const t = e.composedPath()[0];
    if (t instanceof HTMLInputElement || t instanceof HTMLTextAreaElement || (t instanceof HTMLElement && t.isContentEditable)) return;
    const first = this.renderRoot.querySelector<HTMLInputElement>('.search input');
    if (!first) return;
    e.preventDefault();
    first.focus();
  }

  private submit(e: SubmitEvent): void {
    e.preventDefault();
    const f = new FormData(e.currentTarget as HTMLFormElement);
    const v = (k: string) => String(f.get(k) ?? '').trim() || undefined;
    void this.search({ changeSet: v('changeSet'), record: v('record'), actor: v('actor'), from: dayStart(v('from') ?? ''), to: dayStart(v('to') ?? '', 1) });
  }

  private async more(): Promise<void> {
    if (!this.next || this.loading) return;
    const gen = this.generation;
    this.loading = true;
    try {
      const page = await this.api.listAudit({ ...this.query, cursor: this.next, limit: this.pageSize });
      if (gen !== this.generation) return;
      const seen = new Set(this.items.map((i) => i.seq));
      this.items = [...this.items, ...page.items.filter((i) => !seen.has(i.seq))];
      this.next = page.next;
    } catch (e) {
      this.error = this.readErrorText(e);
    } finally {
      this.loading = false;
    }
  }

  private async verify(): Promise<void> {
    if (this.verifying) return;
    this.verifying = true;
    try {
      this.verified = await this.api.verifyAudit(this.query.changeSet);
    } catch (e) {
      this.verified = e instanceof ApiError && e.status === 403 ? this.t('audit.forbidden') : this.errorText(e).text;
    } finally {
      this.verifying = false;
    }
  }

  /** The file is chosen first, in the click itself (the browser asks for the person's click to open its picker). */
  private async export(): Promise<void> {
    if (this.exporting !== null) return;
    const target = await chooseTarget();
    if (!target) {
      this.exported = { kind: 'warn', text: this.t('audit.export.cancelled') };
      return;
    }
    this.exporting = 0;
    this.exported = null;
    const sink = {
      write: (chunk: Uint8Array) => {
        this.exporting = (this.exporting ?? 0) + chunk.byteLength;
        return target.sink.write(chunk);
      },
      close: () => target.sink.close(),
      abort: (r: unknown) => target.sink.abort?.(r),
    };
    try {
      const r = await this.api.exportAudit({ from: this.query.from, to: this.query.to }, sink);
      target.finish(r);
      this.exported = this.outcome(r);
    } catch (e) {
      this.exported = { kind: 'bad', text: e instanceof ApiError && e.status === 403 ? this.t('audit.forbidden') : this.errorText(e).text };
    } finally {
      this.exporting = null;
    }
  }

  /** "Export incomplete" (do not rely on the file) apart from "the log does not check out" (the file is whole). */
  private outcome(r: AuditExport): Outcome {
    if (r.gap === 'sink-failed') return { kind: 'bad', text: this.t('audit.export.sink-failed') };
    if (!r.complete || !r.verify) {
      const why = this.t(`audit.export.gap.${r.gap ?? 'no-verify-line'}` as MessageKey);
      return { kind: 'bad', text: this.t('audit.export.incomplete', { why }) };
    }
    const seq = r.upToSeq ?? '?';
    if (!r.verify.intact) return { kind: 'warn', text: this.t('audit.export.broken', { n: r.entries, seq, first: r.verify.firstBroken ?? '?' }) };
    return { kind: 'ok', text: this.t('audit.export.done', { n: r.entries, seq }) };
  }

  private form(): unknown {
    const t = this.t.bind(this);
    const q = this.query;
    const day = (iso: string | undefined, minusDays = 0) => {
      if (!iso) return '';
      const d = new Date(iso);
      d.setDate(d.getDate() - minusDays);
      return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    };
    const field = (name: string, label: MessageKey, value: string, type = 'text', hint?: MessageKey) =>
      html`<label class="field">
        <span>${t(label)}</span>
        <input name=${name} type=${type} .value=${value} placeholder=${hint ? t(hint) : ''} aria-description=${hint ? t(hint) : nothing} autocomplete="off" />
      </label>`;
    return html`<form class="search" part="search" role="search" aria-label=${t('audit.search')} @submit=${(e: SubmitEvent) => this.submit(e)}>
      ${field('changeSet', 'audit.change', q.changeSet ?? '', 'text', 'audit.change.hint')}
      ${field('record', 'audit.record', q.record ?? '', 'text', 'audit.record.hint')}
      ${field('actor', 'audit.actor', q.actor ?? '', 'text', 'audit.actor.hint')}
      ${field('from', 'audit.from', day(q.from), 'date')} ${field('to', 'audit.to', day(q.to, 1), 'date')}
      <div class="buttons">
        <button type="submit" class="btn primary" part="button button-primary" ?disabled=${this.loading}>
          ${this.loading ? t('audit.find.busy') : t('audit.find')}
        </button>
        <button type="button" class="btn" part="button" @click=${() => void this.search({})}>${t('audit.clear')}</button>
      </div>
    </form>`;
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    const w = this.words;
    const n = this.items.length;
    const count = t(n === 1 ? 'audit.count.one' : 'audit.count.many', { n });
    return html`<section class="audit" part="audit" aria-labelledby="h" @keydown=${(e: KeyboardEvent) => this.slash(e)}>
      <header class="head">
        <div id="h" class="title" role="heading" aria-level=${this.level}>${t('audit.title')}</div>
        <div class="tools">
          <button type="button" class="btn" part="button" ?disabled=${this.verifying} @click=${() => void this.verify()}>
            ${this.verifying ? t('audit.verify.busy') : this.query.changeSet ? t('audit.verify.change') : t('audit.verify')}
          </button>
          <button type="button" class="btn" part="button" ?disabled=${this.exporting !== null} @click=${() => void this.export()}>
            ${this.exporting !== null ? t('audit.export.busy', { bytes: formatBytes(this.exporting) }) : t('audit.export')}
          </button>
        </div>
      </header>
      ${this.form()}
      <div class="out">
        ${typeof this.verified === 'object' && this.verified ? verifyLine(w, this.verified) : nothing}
        ${typeof this.verified === 'string' ? html`<p class="alert" role="alert">${this.verified}</p>` : nothing}
        ${this.exported ? html`<p class="outcome" part="export-result" role="status" data-kind=${this.exported.kind}>${this.exported.text}</p>` : nothing}
        ${this.staffOnly ? html`<p class="note" role="status">${t('error.staff-only')}</p>` : nothing}
        ${this.forbidden ? html`<p class="note" role="status">${t('audit.forbidden')}</p>` : nothing}
        ${this.error ? html`<p class="alert" role="alert">${this.error}</p>` : nothing}
        ${!this.forbidden && !this.staffOnly && !this.error && !this.loading
          ? html`<p class="count" role="status">${n === 0 ? t('audit.empty') : this.next ? t('audit.count.more', { count }) : count}</p>`
          : nothing}
        ${n > 0 ? journal(w, this.items, typeof this.verified === 'object' ? this.verified : null, (id) => this.openChange({ changeId: id }), true) : nothing}
        ${this.next
          ? html`<div class="more">
              <button type="button" class="btn" part="button" ?disabled=${this.loading} @click=${() => void this.more()}>
                ${this.loading ? t('list.more.busy') : t('list.more')}
              </button>
            </div>`
          : nothing}
      </div>
    </section>`;
  }
}

function formatBytes(n: number): string {
  return n < 1024 ? `${n} B` : n < 1024 * 1024 ? `${(n / 1024).toFixed(0)} KB` : `${(n / 1024 / 1024).toFixed(1)} MB`;
}

define('vetoable-audit', VetoableAudit);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-audit': VetoableAudit;
  }
}
