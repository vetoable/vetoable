// <vetoable-record-badge entity="Order" key="10249">: the small sign on a record's page that a change waits for it
// (design §2, window 5). It "appears by itself": it re-reads its summary whenever lists may have changed (an event, a
// poll, a decision) and shows nothing when nothing is open or the person may not read the record (404). The counts are
// only the changes this person may see; past 100 the server says capped and the badge says "100+". Choosing it fires
// vetoable-open {changeId, entity, key} for the host to open the newest change or the record's history.
import { css, html, nothing, type PropertyDeclarations, type PropertyValues } from 'lit';
import { ApiError, recordKeyParts, type RecordSummary } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { sharedStyles, stageIcon } from '../shared.js';
import '../change/vetoable-change-dialog.js';

export class VetoableRecordBadge extends VetoableElement {
  static override styles = [
    theme,
    sharedStyles,
    css`
      :host {
        display: inline-block;
        container-type: normal;
      }
      .badge {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        min-height: 32px;
        padding: 4px 8px;
        border-radius: var(--_radius-code);
        border: 1px solid color-mix(in srgb, var(--_accent) 35%, var(--_line));
        background: var(--_bg);
        color: var(--_accent);
        font-weight: 600;
        font-size: var(--_xs);
        line-height: 1;
        cursor: pointer;
      }
      .badge[data-kind='approved'] {
        border-color: color-mix(in srgb, var(--_add) 35%, var(--_line));
        color: var(--_add);
      }
      .badge svg {
        width: 16px;
        height: 11px;
      }
      .badge:focus-visible {
        outline: 2px solid var(--_accent);
        outline-offset: 2px;
      }
    `,
  ];

  static override properties: PropertyDeclarations = {
    entity: { reflect: true },
    recordKey: { attribute: 'key', reflect: true },
    summary: { state: true },
  };

  declare entity: string | null;
  /** The record's key as changes show it (a composite key escaped: use recordKey(...parts)). */
  declare recordKey: string | null;
  declare protected summary: RecordSummary | null;

  private offLists: (() => void) | null = null;
  private generation = 0;

  constructor() {
    super();
    this.entity = null;
    this.recordKey = null;
    this.summary = null;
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
    if (changed.has('entity') || changed.has('recordKey')) void this.refresh();
  }

  /** Re-read the summary (a read: no gesture). */
  async refresh(): Promise<void> {
    const gen = ++this.generation;
    if (!this.entity || !this.recordKey) {
      this.summary = null;
      return;
    }
    try {
      const s = await this.api.recordSummary(this.entity, this.recordKey);
      if (gen === this.generation) this.summary = s;
    } catch (e) {
      if (gen !== this.generation) return;
      this.summary = null;
      // 404: the record is not this person's to read, or does not exist - the badge stays away quietly.
      if (!(e instanceof ApiError && e.status === 404)) this.errorText(e);
    }
  }

  private text(s: RecordSummary): { kind: 'waiting' | 'approved'; text: string } | null {
    const n = (k: 'waiting' | 'approved') => s[k];
    const words = (k: 'waiting' | 'approved') =>
      this.t(s.capped ? `badge.${k}.capped` : n(k) === 1 ? `badge.${k}.one` : `badge.${k}.many`, { n: n(k) });
    if (s.waiting > 0) return { kind: 'waiting', text: words('waiting') };
    if (s.approved > 0) return { kind: 'approved', text: words('approved') };
    return null;
  }

  /** [empty] on the host while there is nothing to show, so a host can hide the space around it. */
  protected override updated(): void {
    this.toggleAttribute('empty', !(this.summary && this.text(this.summary)));
  }

  private choose(): void {
    const s = this.summary;
    if (s) this.openChange({ changeId: s.lastChangeId, entity: s.entity, key: s.key });
  }

  protected override render(): unknown {
    const s = this.summary;
    const shown = s ? this.text(s) : null;
    const record = `${this.entity ?? ''} ${recordKeyParts(this.recordKey ?? '').join(' · ')}`.trim();
    return html`<span role="status">
      ${shown
        ? html`<button
            type="button"
            class="badge"
            part="badge"
            data-kind=${shown.kind}
            aria-label=${this.t('badge.label', { text: shown.text, record })}
            @click=${() => this.choose()}
          >
            ${stageIcon(shown.kind === 'approved' ? 'apply' : 'review', 'pill')} ${shown.text}
          </button>`
        : nothing}
    </span>`;
  }
}

define('vetoable-record-badge', VetoableRecordBadge);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-record-badge': VetoableRecordBadge;
  }
}
