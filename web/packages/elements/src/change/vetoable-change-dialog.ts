// <vetoable-change-dialog>: where a window opens a change (or a record's history) when the host does not (sandbox QA
// pass 6, P7). A window's link fires vetoable-open first; a host that navigates calls preventDefault, and only when none
// did does the window put this dialog next to itself, so a link never does nothing. It sits under the same
// <vetoable-root> as the window, so it uses the same client. A modal <dialog>: Escape or Close shuts it, focus goes back
// to the link, and it removes itself. It decides nothing: the card inside is the ordinary <vetoable-change>.
import { css, html, nothing, type PropertyDeclarations } from 'lit';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { entityWords } from './describe.js';
import './vetoable-change.js';
import '../records/vetoable-record-history.js';

/**
 * The page behind an open dialog does not scroll (rehearsal 2: the wheel at the dialog's end scrolled the shop). One lock
 * for any number of dialogs: the first takes it, the last gives the page its own overflow back.
 */
let locks = 0;
let pageOverflow = '';
let pageGutter = '';

function lockPage(): void {
  if (locks++ === 0) {
    const html = document.documentElement;
    pageOverflow = html.style.overflow;
    pageGutter = html.style.scrollbarGutter;
    // The scrollbar's room stays while it is hidden, so the page behind does not jump sideways; only while locked, so a
    // host that never opens a dialog is untouched.
    html.style.scrollbarGutter = 'stable';
    html.style.overflow = 'hidden';
  }
}

function unlockPage(): void {
  if (locks === 0) return;
  if (--locks > 0) return;
  const html = document.documentElement;
  html.style.overflow = pageOverflow;
  html.style.scrollbarGutter = pageGutter;
  if (html.getAttribute('style') === '') html.removeAttribute('style'); // the page as it was, no empty style left
}

export class VetoableChangeDialog extends VetoableElement {
  static override properties: PropertyDeclarations = {
    changeId: { attribute: 'change-id' },
    entity: {},
    recordKey: { attribute: 'record-key' },
  };

  static override styles = [
    theme,
    css`
      :host {
        display: contents;
      }
      dialog {
        width: min(760px, calc(100vw - 24px));
        max-height: calc(100vh - 48px);
        padding: 0;
        border: 1px solid var(--_line);
        border-radius: var(--_radius);
        background: var(--_bg);
        color: var(--_ink);
        overflow: auto;
        /* Its end is its own: scrolling past it never moves the page behind. */
        overscroll-behavior: contain;
      }
      dialog::backdrop {
        background: rgb(0 0 0 / 0.45);
      }
      .bar {
        position: sticky;
        top: 0;
        display: flex;
        justify-content: flex-end;
        padding: 8px;
        background: var(--_bg);
        z-index: 1;
      }
      .body {
        padding: 0 var(--_space) var(--_space);
      }
    `,
  ];

  /** The change to show; without one, the history of entity + record-key. */
  declare changeId: string | null;
  declare entity: string | null;
  declare recordKey: string | null;

  constructor() {
    super();
    this.changeId = null;
    this.entity = null;
    this.recordKey = null;
  }

  private locked = false;

  protected override firstUpdated(): void {
    const d = this.renderRoot.querySelector('dialog')!;
    d.addEventListener('close', () => {
      this.release();
      this.remove();
    });
    d.showModal();
    if (!this.locked) {
      this.locked = true;
      lockPage();
    }
  }

  override disconnectedCallback(): void {
    super.disconnectedCallback();
    this.release(); // taken out without closing (the host cleared the page): the page scrolls again
  }

  private release(): void {
    if (!this.locked) return;
    this.locked = false;
    unlockPage();
  }

  /** Shut it (as Escape does); it removes itself. */
  close(): void {
    this.renderRoot.querySelector('dialog')?.close();
  }

  protected override render(): unknown {
    const { t } = this.words;
    const label = this.changeId ? t('dialog.change') : t('history.title', { record: `${this.entity ? entityWords(this.entity).toLowerCase() : ''} ${this.recordKey ?? ''}`.trim() });
    return html`<dialog part="dialog" aria-label=${label}>
      <div class="bar">
        <button type="button" class="btn" part="button" @click=${() => this.close()}>${t('dialog.close')}</button>
      </div>
      <div class="body">
        ${this.changeId
          ? html`<vetoable-change change-id=${this.changeId} heading-level="2" theme=${this.theme ?? nothing} base-url=${this.baseUrl ?? nothing}></vetoable-change>`
          : html`<vetoable-record-history
              entity=${this.entity ?? ''}
              key=${this.recordKey ?? ''}
              heading-level="2"
              theme=${this.theme ?? nothing}
              base-url=${this.baseUrl ?? nothing}
            ></vetoable-record-history>`}
      </div>
    </dialog>`;
  }
}

define('vetoable-change-dialog', VetoableChangeDialog);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-change-dialog': VetoableChangeDialog;
  }
}
