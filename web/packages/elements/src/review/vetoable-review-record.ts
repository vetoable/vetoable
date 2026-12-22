// <vetoable-review-record days="30">: how the assistant is doing (ADR 0024 step 1). One row per action - Decided, Right first
// time (a bar; only the count under 10 decided), Taken back, Redone by a person - and the reasons people gave when they
// said no, under each row. A window of 7, 30 or 90 days. Only for someone /meta says may see it; the server decides on every
// read (403 for anyone else). It reads and shows; it changes nothing.
import { html, nothing, type PropertyDeclarations, type PropertyValues } from 'lit';
import type { ReviewRecord, ReviewRow } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { formatWhen } from '../change/parts.js';
import { reviewStyles } from './styles.js';

const WINDOWS = [7, 30, 90] as const;
type Days = (typeof WINDOWS)[number];
const DAY = 86_400_000;

export class VetoableReviewRecord extends VetoableElement {
  static override styles = [theme, reviewStyles];

  static override properties: PropertyDeclarations = {
    days: { type: Number, reflect: true },
    record: { state: true },
    opened: { state: true },
    loading: { state: true },
    error: { state: true },
  };

  /** The window: 7, 30 (default) or 90 days before now. */
  declare days: number;
  declare protected record: ReviewRecord | null;
  /** The rows whose reasons are open, by "agent|action". */
  declare protected opened: ReadonlySet<string>;
  declare protected loading: boolean;
  declare protected error: string | null;

  private generation = 0;

  constructor() {
    super();
    this.days = 30;
    this.record = null;
    this.opened = new Set();
    this.loading = true;
    this.error = null;
  }

  protected override willUpdate(changed: PropertyValues<this>): void {
    if (changed.has('days')) void this.load();
  }

  private get window(): Days {
    return (WINDOWS as readonly number[]).includes(Number(this.days)) ? (Number(this.days) as Days) : 30;
  }

  async load(): Promise<void> {
    const gen = ++this.generation;
    this.loading = true;
    this.error = null;
    try {
      const now = Date.now();
      const record = await this.api.getReviewRecord({ from: new Date(now - this.window * DAY).toISOString(), to: new Date(now).toISOString() });
      if (gen === this.generation) this.record = record;
    } catch (e) {
      if (gen === this.generation) this.error = this.readErrorText(e);
    } finally {
      if (gen === this.generation) this.loading = false;
    }
  }

  private pick(e: Event): void {
    this.days = Number((e.target as HTMLSelectElement).value);
  }

  private toggle(key: string): void {
    const next = new Set(this.opened);
    if (!next.delete(key)) next.add(key);
    this.opened = next;
  }

  /** A bar and a percentage from `minDecided` decided; below that, only the count ("4 of 7"). */
  private right(r: ReviewRow, min: number): unknown {
    const t = this.t.bind(this);
    if (r.decided === 0 || r.rightFirstTime === null) return html`<span class="muted" part="count">${t('review.right.none')}</span>`;
    if (r.decided < min)
      return html`<span part="count" title=${t('review.right.few', { min })}>${t('review.right.count', { applied: r.applied, decided: r.decided })}</span>`;
    const pct = Math.round(r.rightFirstTime * 100);
    return html`<span class="right" part="bar"><progress max="100" .value=${pct} aria-label=${t('review.right.bar', { pct })}></progress>
      <span class="num">${t('review.right.pct', { pct })}</span></span>`;
  }

  /** The button in its own cell; the list, when open, is a row of its own under the action's row. */
  private reasonsButton(r: ReviewRow, key: string): unknown {
    const t = this.t.bind(this);
    if (r.rejected === 0) return nothing;
    if (r.reasons.length === 0) return html`<span class="muted" part="reasons-none">${t('review.reasons.none')}</span>`;
    return html`<button type="button" class="linkish" part="reasons-toggle" aria-expanded=${this.opened.has(key) ? 'true' : 'false'} aria-controls=${this.listId(r)} @click=${() => this.toggle(key)}>
      ${t('review.reasons', { n: r.reasons.length })}</button>`;
  }

  private listId(r: ReviewRow): string {
    return `reasons-${this.record!.items.indexOf(r)}`;
  }

  private reasonsList(r: ReviewRow, key: string): unknown {
    const t = this.t.bind(this);
    if (!this.opened.has(key) || r.reasons.length === 0) return nothing;
    return html`<tr part="reasons-row"><td colspan="6"><ul id=${this.listId(r)} class="reasons" part="reasons" aria-label=${t('review.reasons.list', { action: r.actionLabel })}>
      ${r.reasons.map(
        (x) => html`<li part="reason"><span class="what">${t('review.reason.by', { by: x.by, when: formatWhen(x.at) })} — ${x.title}</span>
          <span class="why">${x.reason.trim() === '' ? t('review.reason.blank') : x.reason}</span></li>`,
      )}
      ${r.moreReasons ? html`<li class="muted">${t('review.reasons.more')}</li>` : nothing}
    </ul></td></tr>`;
  }

  private table(rec: ReviewRecord): unknown {
    const t = this.t.bind(this);
    const several = new Set(rec.items.map((r) => r.agent)).size > 1;
    return html`<div class="scroll"><table part="table">
      <caption>${t('review.table')}</caption>
      <thead><tr>
        <th scope="col">${t('review.col.action')}</th><th scope="col">${t('review.col.decided')}</th><th scope="col">${t('review.col.right')}</th>
        <th scope="col">${t('review.col.back')}</th><th scope="col">${t('review.col.redone')}</th><th scope="col">${t('review.col.reasons')}</th>
      </tr></thead>
      <tbody>
        ${rec.items.map((r) => {
          const key = `${r.agent}|${r.action}`;
          return html`<tr part="row">
            <th scope="row"><span class="action">${r.actionLabel}</span>${several ? html`<span class="who">${r.agentName}</span>` : nothing}</th>
            <td class="num" part="decided">${r.decided} ${r.waiting > 0 ? html`<span class="muted">${t('review.waiting', { n: r.waiting })}</span>` : nothing}</td>
            <td>${this.right(r, rec.minDecided)}</td>
            <td class="num" part="taken-back">${r.takenBack}</td>
            <td class="num" part="redone">${r.redone}</td>
            <td>${this.reasonsButton(r, key)}</td>
          </tr>${this.reasonsList(r, key)}`;
        })}
      </tbody>
    </table></div>`;
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    const rec = this.record;
    return html`<div class="review" part="review" aria-busy=${this.loading ? 'true' : 'false'}>
      <header class="head">
        <div class="title" role="heading" aria-level=${this.level}>${t('review.title')}</div>
        <label part="window"><span class="muted">${t('review.window')}</span>
          <select @change=${(e: Event) => this.pick(e)}>
            ${WINDOWS.map((d) => html`<option value=${d} ?selected=${d === this.window}>${t(`review.window.${d}` as const)}</option>`)}
          </select>
        </label>
      </header>
      <p class="intro">${t('review.intro')}</p>
      ${this.error
        ? html`<p class="alert" role="alert">${this.error}</p>`
        : rec === null
          ? html`<p class="empty">${t('review.loading')}</p>`
          : rec.items.length === 0
            ? html`<p class="empty" part="empty">${t('review.empty')}</p>`
            : this.table(rec)}
    </div>`;
  }
}

define('vetoable-review-record', VetoableReviewRecord);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-review-record': VetoableReviewRecord;
  }
}
