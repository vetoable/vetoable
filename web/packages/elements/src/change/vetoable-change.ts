// <vetoable-change change-id="…">: one change, opened from a list or straight from a link (an email, Slack, a ticket).
// Who asked (and through which assistant), why you, the business diff with before / after and "now", what happens after
// it's applied, approvals and decisions, and buttons strictly from the server's can* flags for this person and this
// version (U1). No optimistic status: "Approving…" until the server answers, then only its answer is drawn (U2). A
// decision carries the version the person saw (If-Match); if the change moved on, the card says so and shows it as it is
// now (U9). Writes happen only inside the click of their own button (U10).
import { html, nothing, type PropertyDeclarations, type PropertyValues } from 'lit';
import { ApiError, recordKeyParts, withGesture, type Change, type DecisionName, type Meta } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { shownStatus, statusLabel } from './parts.js';
import { loadExtensionModule } from '../console/extension-module.js';
import { banner, body, header, more, where, type CardWords } from './card-view.js';
import '../runs/vetoable-agent-run.js';
import { mainAmount, titleOf } from './describe.js';
import { ChangeFollower } from './follow.js';
import { cardStyles, diffStyles } from './styles.js';
import { questionStyles } from './questions-styles.js';
import { askLink, mayAsk, questionsSection, QuestionThread } from './questions.js';
import { sharedStyles } from '../shared.js';
import type { MessageKey } from '../messages.js';

type Busy = DecisionName | null;
interface Notice {
  kind: 'moved' | 'error';
  text: string;
}

export interface DecidedDetail {
  changeId: string;
  action: DecisionName;
  status: string;
  version: number;
  /** On take back: the new change that takes this one back. */
  newChangeId?: string;
}

export class VetoableChange extends VetoableElement {
  static override styles = [theme, sharedStyles, cardStyles, diffStyles, questionStyles];
  static override properties: PropertyDeclarations = {
    changeId: { attribute: 'change-id', reflect: true },
    compact: { type: Boolean, reflect: true },
    statusSentence: { attribute: 'status-sentence', type: Boolean },
    runOpen: { state: true },
    moreOpen: { state: true },
    busy: { state: true },
    rejecting: { state: true },
    withdrawing: { state: true },
    notice: { state: true },
    announce: { state: true },
    armed: { state: true },
    meta: { state: true },
    extReady: { state: true },
  };

  /** The change to show (uuid). */
  declare changeId: string | null;
  /** The chat's form: the header and the buttons, the rest folded under "What will change". */
  declare compact: boolean;
  /** Where the change stands in one sentence instead of the status pill (the staff chat, spec §4). */
  declare statusSentence: boolean;
  declare protected runOpen: boolean;
  /** The compact card's More details are open. */
  declare protected moreOpen: boolean;
  declare protected busy: Busy;
  declare protected rejecting: boolean;
  /** Withdraw asks first, in the card, like Reject (QA pass 6 P19). */
  declare protected withdrawing: boolean;
  declare protected notice: Notice | null;
  declare protected announce: string;
  /** Approve by keyboard is two presses of A (the founder's rule): the first arms it, for this version, for ARM_MS. */
  declare protected armed: { version: number } | null;
  /** What the server offers this person (GET /meta, once): the questions thread needs the feature and staff. */
  declare protected meta: Meta | null;
  /** Console extensions whose module is loaded for a card's slot (ADR 0026). */
  declare protected extReady: Record<string, boolean>;
  private disarmTimer: ReturnType<typeof setTimeout> | null = null;

  /** Loading, watching and re-reading the change (./follow.ts). */
  private readonly data = new ChangeFollower(this, { api: () => this.api, errorText: (e) => ({ text: this.readErrorText(e) }) });
  /** The questions thread (./questions.ts): after the decision row, staff only, while /meta says the feature is on. */
  private readonly thread = new QuestionThread(this, {
    api: () => this.api,
    errorText: (e) => this.errorText(e),
    reloadChange: () => void this.data.reload(),
    t: (k, p) => this.t(k, p),
  });
  private lastStatus: string | null = null;
  private reasonText = '';

  constructor() {
    super();
    this.changeId = null;
    this.compact = false;
    this.statusSentence = false;
    this.runOpen = false;
    this.moreOpen = false;
    this.busy = null;
    this.rejecting = false;
    this.withdrawing = false;
    this.notice = null;
    this.announce = '';
    this.armed = null;
    this.meta = null;
    this.extReady = {};
  }

  override connectedCallback(): void {
    super.connectedCallback();
    this.api.meta().then(
      (m) => (this.meta = m),
      () => (this.meta = null),
    );
  }

  protected get change(): Change | null {
    return this.data.change;
  }

  protected get gone(): boolean {
    return this.data.gone;
  }

  protected get loadError(): string | null {
    return this.data.loadError;
  }

  /** The compact card's More details, just opened: what opened comes into view in whatever scrolls around the card. */
  protected override updated(changed: PropertyValues<this>): void {
    if ((changed as Map<string, unknown>).has('moreOpen') && this.moreOpen)
      this.renderRoot.querySelector<HTMLElement>('[part=compact-body]')?.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  }

  protected override willUpdate(changed: PropertyValues<this>): void {
    if (changed.has('changeId') && this.changeId !== this.data.id) {
      this.notice = null;
      this.rejecting = false;
      this.withdrawing = false;
      this.lastStatus = null;
      this.disarm();
      this.data.follow(this.changeId);
      this.thread.follow(this.changeId);
    }
    // A new version is a new decision: an armed A does not carry over.
    if (this.armed && this.change?.version !== this.armed.version) this.disarm();
    // Announce a status change once, to screen readers (live region).
    if (this.change) {
      const s = shownStatus(this.change);
      if (this.lastStatus !== null && this.lastStatus !== s) this.announce = this.t('announce.status', { status: statusLabel(this.t.bind(this), s) });
      this.lastStatus = s;
    }
  }

  /** Re-read the change now (a read: no gesture needed). */
  reload(): Promise<void> {
    return this.data.reload();
  }

  // ---- actions -----------------------------------------------------------------------------------------------------

  /** Runs one decision inside the click that asked for it. The call starts synchronously, before any await (U10). */
  private act(e: Event, action: DecisionName, reason?: string | null, shortcut?: Element): void {
    const c = this.change;
    if (!c || this.busy) return;
    this.busy = action;
    this.notice = null;
    let call: Promise<Change>;
    try {
      call = withGesture(
        e,
        () => {
        switch (action) {
          case 'approve':
            return this.api.approve(c.id, c.version);
          case 'reject':
            return this.api.reject(c.id, c.version, reason ?? null);
          case 'withdraw':
            return this.api.withdraw(c.id, c.version);
          case 'apply':
            return this.api.apply(c.id, c.version);
          case 'revert':
            return this.api.revert(c.id, c.version);
          // (shortcut: the keydown that pressed this button; the guard checks its data-key - spec check 6)
        }
        },
        shortcut,
      );
    } catch (err) {
      call = Promise.reject(err);
    }
    call.then(
      (after) => {
        this.rejecting = false;
        this.withdrawing = false;
        const detail: DecidedDetail = { changeId: c.id, action, status: after.id === c.id ? after.status : (this.change?.status ?? c.status), version: after.version };
        if (after.id !== c.id) detail.newChangeId = after.id;
        this.emit('vetoable-decided', detail);
      },
      (err: unknown) => {
        if (err instanceof ApiError && err.movedOn) this.notice = { kind: 'moved', text: this.t('error.version-mismatch') };
        else if (err instanceof ApiError && err.status === 404) this.data.markGone();
        else {
          const { code, text } = this.errorText(err);
          this.notice = { kind: code === 'conflict' || code === 'forbidden' ? 'moved' : 'error', text };
        }
        if (err instanceof ApiError && err.movedOn) this.emit('vetoable-error', { code: 'version-mismatch', status: 412, traceId: err.traceId });
      },
    ).finally(() => {
      this.busy = null;
      // Focus stays on the card after an action (design §10), so the keyboard does not fall to the page.
      void this.updateComplete.then(() => this.renderRoot.querySelector<HTMLElement>('.card')?.focus({ preventScroll: true }));
    });
  }

  /**
   * The card's keys (spec check 6), only while the card has the focus and never while typing: A presses Approve (the
   * gesture guard checks the trusted keydown against the button's data-key), R opens Reject's reason step - it never
   * rejects on its own.
   */
  private onKey(e: KeyboardEvent): void {
    // A held key never counts; anything but A disarms an armed Approve.
    if (e.repeat) return;
    const key = e.key.toLowerCase();
    if (key !== 'a') this.disarm();
    if (e.ctrlKey || e.altKey || e.metaKey) return this.disarm();
    const t = e.composedPath()[0];
    if (t instanceof HTMLInputElement || t instanceof HTMLTextAreaElement || (t instanceof HTMLElement && t.isContentEditable)) return this.disarm();
    const c = this.change;
    if (!c || (key !== 'a' && key !== 'r')) return;
    const button = this.renderRoot.querySelector<HTMLButtonElement>(`[part~=actions] button[data-key="${key}"]`);
    if (!button || button.disabled) return;
    e.preventDefault();
    if (key === 'r') return this.openReject();
    // Approve by keyboard: the first trusted A arms it (no write), the second within ARM_MS on this version writes,
    // through the gesture guard like any shortcut.
    if (!this.armed || this.armed.version !== c.version) {
      if (!e.isTrusted) return;
      this.armed = { version: c.version };
      this.announce = this.t('action.approve.armed', { what: this.armedWhat(c) });
      this.disarmTimer = setTimeout(() => this.disarm(), VetoableChange.ARM_MS);
      return;
    }
    this.disarm();
    this.act(e, 'approve', undefined, button);
  }

  /** How long an armed A waits for the second press. */
  static ARM_MS = 2000;

  private armedWhat(c: Change): string {
    return mainAmount(this.words, c) ?? titleOf(this.words, c, recordKeyParts);
  }

  private disarm(): void {
    if (this.disarmTimer) clearTimeout(this.disarmTimer);
    this.disarmTimer = null;
    if (this.armed) {
      this.armed = null;
      this.announce = '';
    }
  }

  /** Focus leaving the card disarms an armed A. */
  private onFocusOut(e: FocusEvent): void {
    const to = e.relatedTarget as Node | null;
    const card = e.currentTarget as Element;
    if (!to || !(card.contains(to) || this.renderRoot.contains(to))) this.disarm();
  }

  override disconnectedCallback(): void {
    super.disconnectedCallback();
    this.disarm();
  }

  private openWithdraw(): void {
    this.withdrawing = true;
    void this.updateComplete.then(() => this.renderRoot.querySelector<HTMLElement>('.withdraw-form [data-action=withdraw]')?.focus());
  }

  private openReject(): void {
    this.rejecting = true;
    this.reasonText = '';
    void this.updateComplete.then(() => this.renderRoot.querySelector<HTMLInputElement>('#reason')?.focus());
  }

  /** The Reject button's click, or Enter in the reason field (a submit is never a gesture: see the guard). */
  private rejectNow(e: Event): void {
    if (e instanceof KeyboardEvent && e.key !== 'Enter') return;
    e.preventDefault();
    const r = this.reasonText.trim();
    this.act(e, 'reject', r === '' ? null : r);
  }

  // ---- render ------------------------------------------------------------------------------------------------------

  private button(action: DecisionName, label: MessageKey, busyLabel: MessageKey, primary: boolean, reason?: string, key?: string): unknown {
    const busy = this.busy === action;
    return html`<button
      data-key=${key ?? nothing}
      type="button"
      class=${action === 'reject' ? (primary ? 'btn danger lead' : 'btn danger') : primary ? 'btn primary' : 'btn'}
      part=${primary ? 'button button-primary' : 'button'}
      data-action=${action}
      ?disabled=${this.busy !== null || this.connection === 'offline'}
      aria-busy=${busy ? 'true' : 'false'}
      @click=${(e: Event) => this.act(e, action, reason)}
    >
      ${busy
        ? this.t(busyLabel)
        : action === 'approve' && this.armed && this.change
          ? this.t('action.approve.armed', { what: this.armedWhat(this.change) })
          : this.t(label)}
      ${key && !busy ? html`<kbd aria-hidden="true">${key.toUpperCase()}</kbd>` : nothing}
    </button>`;
  }

  /** Buttons strictly from can* (U1). Reject goes with approve: the server has one right to decide and checks it again. */
  private actions(c: Change): unknown {
    const waiting = c.status === 'waiting';
    const out: unknown[] = [];
    if (c.can.approve && waiting && !this.rejecting) {
      if (c.outOfDate) {
        out.push(this.button('reject', 'action.reject.out-of-date', 'action.reject.busy', true, this.t('action.reject.out-of-date.reason')));
        out.push(this.button('approve', 'action.approve.anyway', 'action.approve.busy', false, undefined, 'a'));
      } else {
        out.push(this.button('approve', 'action.approve', 'action.approve.busy', true, undefined, 'a'));
        out.push(html`<button type="button" class="btn danger" part="button" data-key="r" ?disabled=${this.busy !== null} @click=${() => this.openReject()}>
          ${this.t('action.reject.open')} <kbd aria-hidden="true">R</kbd>
        </button>`);
      }
    }
    if (c.can.apply) out.push(this.button('apply', 'action.apply', 'action.apply.busy', out.length === 0));
    if (c.can.withdraw && !this.withdrawing)
      out.push(html`<button type="button" class=${this.compact ? 'btn quiet' : 'btn'} part="button" ?disabled=${this.busy !== null} @click=${() => this.openWithdraw()}>
        ${this.t('action.withdraw.open')}
      </button>`);
    // Take back only when it would really be proposed (canTakeBack: the right and a way back, ADR 0016 §18).
    if (c.canTakeBack) out.push(this.button('revert', 'action.revert', 'action.revert.busy', false));

    const form =
      this.rejecting && c.can.approve && waiting
        ? html`<form class="reject-form" @submit=${(e: SubmitEvent) => e.preventDefault()}>
            <label for="reason">${this.t('action.reject.reason')}</label>
            <input id="reason" name="reason" maxlength="500" autocomplete="off" data-action="reject" @keydown=${(e: KeyboardEvent) => this.rejectNow(e)} @input=${(e: InputEvent) => (this.reasonText = (e.target as HTMLInputElement).value)} />
            <div class="actions">
              <button type="button" class="btn danger" part="button button-danger" data-action="reject" ?disabled=${this.busy !== null || this.connection === 'offline'} @click=${(e: Event) => this.rejectNow(e)}>
                ${this.busy === 'reject' ? this.t('action.reject.busy') : this.t('action.reject')}
              </button>
              <button type="button" class="btn" part="button" ?disabled=${this.busy !== null} @click=${() => (this.rejecting = false)}>${this.t('action.cancel')}</button>
            </div>
          </form>`
        : nothing;

    const confirmWithdraw =
      this.withdrawing && c.can.withdraw
        ? html`<div class="reject-form withdraw-form" role="group" aria-labelledby="withdraw-q">
            <p id="withdraw-q">${this.t('action.withdraw.confirm')}</p>
            <div class="actions">
              ${this.button('withdraw', 'action.withdraw', 'action.withdraw.busy', true)}
              <button type="button" class="btn" part="button" ?disabled=${this.busy !== null} @click=${() => (this.withdrawing = false)}>${this.t('action.withdraw.keep')}</button>
            </div>
          </div>`
        : nothing;

    const more = this.compact
      ? html`<button type="button" class="more-toggle" part="more-toggle" aria-expanded=${this.moreOpen ? 'true' : 'false'} @click=${() => (this.moreOpen = !this.moreOpen)}>${this.t('card.details')} ${this.moreOpen ? '▾' : '▸'}</button>`
      : nothing;
    return html`${form}${confirmWithdraw}
      ${out.length > 0 || this.compact
        ? html`<div class="actions" part="actions" role="group" aria-label=${this.t('actions.label')}>${out}<slot name="actions-extra"></slot>${this.compact ? askLink(this.cardWords, c, mayAsk(this.meta)) : nothing}${more}</div>`
        : html`<slot name="actions-extra"></slot>`}`;
  }

  private get cardWords(): CardWords {
    return {
      ...this.words,
      server: (x) => this.server(x),
      level: this.level,
      subLevel: this.subLevel,
      // The host may take it over (vetoable-open-run, cancelable); else the steps open right here (product map §6).
      openRun: (runId) => {
        if (this.runOpen || this.emit('vetoable-open-run', { runId }, true)) this.runOpen = !this.runOpen;
      },
      runOpen: this.runOpen,
      openChange: (changeId) => this.openChange({ changeId }),
      extensions: this.meta?.extensions ?? [],
      extensionReady: (x) => {
        const state = this.extReady[x.id];
        if (state === undefined) {
          // Not inside this render: a property set while rendering would not draw again.
          queueMicrotask(() => {
            if (this.extReady[x.id] !== undefined) return;
            this.extReady = { ...this.extReady, [x.id]: false };
            void loadExtensionModule({ script: x.script, element: x.cardElement ?? x.element }).then((ok) => (this.extReady = { ...this.extReady, [x.id]: ok }));
          });
        }
        return state === true;
      },
    };
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    const live = html`<div class="vh" role="status" aria-live="polite">${this.announce}</div>`;
    if (!this.changeId) return html`<div class="card empty" part="card">${t('no-change')}</div>`;
    if (this.gone)
      return html`<div class="card" part="card" tabindex="-1"><p class="empty" role="status">${t('error.not-found')}</p></div>${live}`;
    const c = this.change;
    if (!c) {
      return html`<div class="card" part="card" aria-busy=${this.loadError ? 'false' : 'true'}>
        ${this.loadError
          ? html`<p class="alert" role="alert">${this.loadError}</p>
              <div class="actions"><button type="button" class="btn" part="button" @click=${() => void this.reload()}>${t('retry')}</button></div>`
          : html`<p class="empty">${t('loading')}</p>`}
      </div>`;
    }
    const w = this.cardWords;
    return html`<article class="card" part="card" tabindex="-1" aria-labelledby="title" data-status=${shownStatus(c)} @keydown=${(e: KeyboardEvent) => this.onKey(e)} @focusout=${(e: FocusEvent) => this.onFocusOut(e)}>
        ${banner(w, this.connection)} ${header(w, c, this.compact, this.statusSentence)}
        ${this.compact ? nothing : body(w, c)}
        ${this.statusSentence ? nothing : where(w, c)}
        ${this.notice ? html`<p class="alert" role="alert" data-kind=${this.notice.kind}>${this.notice.text}</p>` : nothing}
        ${this.actions(c)}
        ${this.compact
          ? this.moreOpen
            ? html`<div class="compact-body" part="compact-body">${body(w, c)} ${more(w, c, false)}</div>`
            : nothing
          : more(w, c)}
        ${this.compact ? nothing : questionsSection(w, c, this.thread, { meta: mayAsk(this.meta), offline: this.connection === 'offline', readOnly: this.api.readOnly })}
      </article>
      ${live}`;
  }
}

define('vetoable-change', VetoableChange);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-change': VetoableChange;
  }
}
