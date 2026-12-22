// <vetoable-assistant console-path="/vetoable">: the assistant in the app (ADR 0016 §22, spec §4). A shell around the same
// <vetoable-chat>: a ✦ launcher at the bottom right of the host's page and a 400 px panel over it - the page is not
// dimmed and stays live (a dialog without aria-modal); full screen on a phone. Focus goes into the chat on opening, Tab
// stays inside the panel, Escape closes it and gives the focus back to the launcher. The chat stays mounted while the
// panel is closed, so an answer on its way is never lost; a dot on the launcher says an answer or a decision on one of
// this thread's suggestions came while it was closed (read state in this browser). Staff only, by /meta, like the bell:
// otherwise nothing at all is drawn. It decides nothing and writes nothing itself.
import { css, html, nothing, type PropertyDeclarations } from 'lit';
import type { Change, Meta } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import '../chat/vetoable-chat.js';
import type { VetoableChat } from '../chat/vetoable-chat.js';

/** What the chat says it holds after each turn or history read (vetoable-chat-update). */
export interface ChatUpdate {
  conversationId: string | null;
  answers: number;
  changeIds: string[];
}

interface Seen {
  conversationId: string | null;
  answers: number;
  versions: Record<string, number>;
}

export class VetoableAssistant extends VetoableElement {
  static override properties: PropertyDeclarations = {
    consolePath: { attribute: 'console-path' },
    meta: { state: true },
    open: { state: true },
    unread: { state: true },
    closing: { state: true },
  };

  static override styles = [
    theme,
    css`
      :host {
        display: contents;
      }
      .launch {
        position: fixed;
        right: var(--vt-assistant-inset, 20px);
        bottom: var(--vt-assistant-inset, 20px);
        z-index: var(--vt-layer, 1000);
        display: grid;
        place-items: center;
        width: 52px;
        height: 52px;
        border: 1px solid var(--_line);
        border-radius: 50%;
        background: var(--_bg);
        box-shadow: var(--_shadow);
        color: var(--_ai);
        font-size: var(--_lg);
        line-height: 1;
        cursor: pointer;
        transition: transform 0.18s cubic-bezier(0.2, 0.7, 0.2, 1);
      }
      .launch:hover {
        transform: translateY(-1px);
      }
      .launch:focus-visible,
      .panel :focus-visible {
        outline: 2px solid var(--_accent);
        outline-offset: 2px;
      }
      .dot {
        position: absolute;
        top: 6px;
        right: 6px;
        width: 9px;
        height: 9px;
        border-radius: 50%;
        background: var(--_ai);
        box-shadow: 0 0 0 2px var(--_bg);
      }
      .panel {
        position: fixed;
        /* The host's own header (its bell, its account) stays visible and clickable above the panel (rehearsal 2). */
        top: var(--vt-assistant-top, 64px);
        right: 0;
        bottom: 0;
        z-index: var(--vt-layer, 1000);
        display: flex;
        flex-direction: column;
        width: min(var(--vt-assistant-width, 400px), 100vw);
        background: var(--_bg);
        color: var(--_ink);
        border-left: 1px solid var(--_line);
        border-radius: 16px 0 0 16px;
        border-top: 1px solid var(--_line);
        overscroll-behavior: contain;
        box-shadow:
          -1px 0 0 var(--_line),
          -14px 0 36px -12px light-dark(rgb(16 18 22 / 0.18), rgb(0 0 0 / 0.6));
        container-type: inline-size;
        transition:
          transform 0.18s cubic-bezier(0.2, 0.7, 0.2, 1),
          opacity 0.18s;
      }
      .panel[hidden] {
        display: none;
      }
      /* Opening and closing: 24 px and a fade, 180 ms (polish 3); none with reduced motion. Opening is a CSS animation of
         a panel that is already open - it never waits for a frame of script, so a click on a busy page opens it at once. */
      .panel[data-state='open'] {
        animation: vt-enter 0.18s cubic-bezier(0.2, 0.7, 0.2, 1);
      }
      @keyframes vt-enter {
        from {
          transform: translateX(24px);
          opacity: 0;
        }
      }
      .panel[data-state='closed'] {
        transform: translateX(24px);
        opacity: 0;
        pointer-events: none;
      }
      @media (prefers-reduced-motion: reduce) {
        .panel,
        .launch {
          transition: none;
        }
        .panel[data-state='open'] {
          animation: none;
        }
        .panel[data-state='closed'] {
          transform: none;
        }
      }
      .top {
        display: flex;
        gap: 12px;
        align-items: center;
        padding: 12px 12px 12px 20px;
        border-bottom: 1px solid var(--_line);
      }
      .title {
        flex: 1;
        margin: 0;
        font-size: var(--_md);
        font-weight: 600;
      }
      /* The header's three actions: quiet text buttons, sans 0.9, the soft surface on hover (polish 4). */
      .ghost {
        display: inline-flex;
        gap: 6px;
        align-items: center;
        min-height: 32px;
        padding: 6px 8px;
        border: 0;
        border-radius: 8px;
        background: transparent;
        color: var(--_muted);
        font: inherit;
        font-size: var(--_sm);
        text-decoration: none;
        white-space: nowrap;
        cursor: pointer;
      }
      .ghost:hover {
        background: var(--_soft);
        color: var(--_ink);
      }
      .close {
        min-width: 32px;
        justify-content: center;
      }
      .close .word {
        display: none;
      }
      vetoable-chat {
        display: block;
        flex: 1;
        min-height: 0;
        --vt-chat-height: 100%;
      }
      /* The panel's own header names it: the chat's would say "Assistant" a second time. */
      vetoable-chat::part(chat-head) {
        display: none;
      }
      vetoable-chat::part(chat) {
        height: 100%;
        border: 0;
        border-radius: 0;
        box-shadow: none;
      }
      .trap {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
      }
      /* A phone: the whole screen, a Close with its word at the top. */
      @media (max-width: 520px) {
        .panel {
          top: 0;
          width: 100vw;
          border-radius: 0;
          border-left: 0;
          border-top: 0;
        }
        .close .word {
          display: inline;
        }

      }
    `,
  ];

  /** The console, for "Open in console ↗" and each card's "Open in Inbox ↗". */
  declare consolePath: string;
  /** undefined: not read yet; 'error': /meta failed - then nothing is drawn. */
  declare protected meta: Meta | null | undefined | 'error';
  declare protected open: boolean;
  declare protected unread: boolean;

  private last: ChatUpdate | null = null;
  private watching = new Map<string, () => void>();

  constructor() {
    super();
    this.consolePath = '/vetoable';
    this.meta = undefined;
    this.open = false;
    this.unread = false;
    this.closing = false;
  }

  override connectedCallback(): void {
    super.connectedCallback();
    document.addEventListener('click', this.coveredClick, true);
    void this.api
      .meta()
      .catch(() => 'error' as const)
      .then((m) => {
        this.meta = m;
        this.unread = this.readSeen().unread === true;
      });
  }

  override disconnectedCallback(): void {
    super.disconnectedCallback();
    document.removeEventListener('click', this.coveredClick, true);
    for (const off of this.watching.values()) off();
    this.watching.clear();
  }

  /**
   * Rehearsal 3, found in the real eShop: right after a page-to-page navigation the host's view transition
   * (@view-transition { navigation: auto }) covers the page with its snapshot, and every click lands on <html>, not on the
   * button under it - the first click did nothing until the transition ended. A person's click that lands on the page's
   * root or body over the ✦ button is that button's click. Only then: a click on anything else of the host is the host's.
   */
  private readonly coveredClick = (e: MouseEvent): void => {
    if (!e.isTrusted || e.button !== 0) return;
    const target = e.composedPath()[0];
    if (target !== document.documentElement && target !== document.body) return;
    const launcher = this.renderRoot?.querySelector<HTMLElement>('.launch');
    if (!launcher) return;
    const r = launcher.getBoundingClientRect();
    if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) return;
    e.preventDefault();
    if (this.open) this.hide();
    else this.show();
  };

  /** Staff, and the chat mapped here (/meta): otherwise nothing at all, not even the launcher. */
  private get shown(): boolean {
    const m = this.meta;
    if (!m || m === 'error') return false;
    return !!m.me?.staff && m.features.chat === true;
  }

  // ---- what was read, kept in this browser -------------------------------------------------------------------------

  private get seenKey(): string {
    const me = this.meta && this.meta !== 'error' ? (this.meta.me?.id ?? '') : '';
    return `vetoable-assistant-seen:${this.api.baseUrl}:${me}`;
  }

  private readSeen(): Partial<Seen> & { unread?: boolean } {
    try {
      return JSON.parse(localStorage.getItem(this.seenKey) ?? '{}') as Partial<Seen> & { unread?: boolean };
    } catch {
      return {};
    }
  }

  private writeSeen(next: Partial<Seen> & { unread?: boolean }): void {
    try {
      localStorage.setItem(this.seenKey, JSON.stringify({ ...this.readSeen(), ...next }));
    } catch {
      /* storage off: the dot lives as long as the page */
    }
  }

  /** Something came while the panel was closed: the dot, remembered. */
  private mark(): void {
    if (this.open) return;
    this.unread = true;
    this.writeSeen({ unread: true });
  }

  /** The chat read its history or got an answer: more answers than seen, while closed, is news. */
  private onUpdate(u: ChatUpdate): void {
    const seen = this.readSeen();
    const known = seen.conversationId === u.conversationId ? (seen.answers ?? 0) : null;
    if (this.open) this.writeSeen({ conversationId: u.conversationId, answers: u.answers });
    else if (known !== null && u.answers > known) this.mark();
    else if (known === null) this.writeSeen({ conversationId: u.conversationId, answers: u.answers }); // first sight: nothing new
    this.last = u;
    // The thread's suggestions: a decision on one, while closed, is news too.
    for (const id of u.changeIds)
      if (!this.watching.has(id)) this.watching.set(id, this.api.watch(id, (c) => this.onChange(id, c)));
  }

  private onChange(id: string, c: Change | null): void {
    if (!c) return;
    const versions = this.readSeen().versions ?? {};
    const before = versions[id];
    this.writeSeen({ versions: { ...versions, [id]: c.version } });
    if (before !== undefined && c.version > before) this.mark();
  }

  // ---- open and close ----------------------------------------------------------------------------------------------

  private get chat(): VetoableChat | null {
    return this.renderRoot.querySelector('vetoable-chat');
  }

  /**
   * Open, at once: the state, aria-expanded and the panel all change in this click (the slide is the panel's CSS
   * animation). Nothing waits for a frame, the chat's reads or the page's own loading (rehearsal 2: the first click did
   * nothing for ~3 s while the page was busy).
   */
  private show(): void {
    this.unread = false;
    this.writeSeen({ unread: false, ...(this.last ? { conversationId: this.last.conversationId, answers: this.last.answers } : {}) });
    this.closing = false;
    this.open = true;
    void this.updateComplete.then(() => this.focusFirst());
  }

  /** Closing: drawn a moment more so it can fade (none with reduced motion), then hidden. */
  declare protected closing: boolean;

  private hide(): void {
    const moving = !matchMedia('(prefers-reduced-motion: reduce)').matches;
    this.closing = moving;
    if (moving) setTimeout(() => (this.closing = false), 180);
    this.open = false;
    void this.updateComplete.then(() => this.renderRoot.querySelector<HTMLElement>('.launch')?.focus({ preventScroll: true }));
  }

  /**
   * Into the chat's box; the chat may still be drawing (not upgraded, or its first render to come): then once it is.
   * preventScroll: the panel is fixed and still sliding in - focusing it must never scroll the host's page.
   */
  private focusFirst(): void {
    const box = this.chat?.shadowRoot?.querySelector<HTMLElement>('textarea');
    if (box) box.focus({ preventScroll: true });
    else
      void customElements.whenDefined('vetoable-chat').then(() =>
        this.chat?.updateComplete.then(() => this.open && this.chat?.shadowRoot?.querySelector<HTMLElement>('textarea')?.focus({ preventScroll: true })),
      );
  }

  /** The last thing in the panel: the chat's ↑ Send, else its box. */
  private focusLast(): void {
    const root = this.chat?.shadowRoot;
    (root?.querySelector<HTMLElement>('.send:not([disabled])') ?? root?.querySelector<HTMLElement>('textarea') ?? this.renderRoot.querySelector<HTMLElement>('.close'))?.focus({ preventScroll: true });
  }

  private key(e: KeyboardEvent): void {
    if (e.key === 'Escape') {
      e.preventDefault();
      this.hide();
    }
  }

  protected override render(): unknown {
    if (!this.shown) return nothing;
    const t = this.t.bind(this);
    const path = this.consolePath.replace(/\/+$/, '');
    return html`<button
        type="button"
        class="launch"
        part="launcher"
        aria-label=${this.unread ? t('assistant.label.new') : t('assistant.label')}
        aria-expanded=${this.open ? 'true' : 'false'}
        aria-controls="panel"
        @click=${() => (this.open ? this.hide() : this.show())}
      >
        <span aria-hidden="true">✦</span>${this.unread ? html`<span class="dot" part="dot" aria-hidden="true"></span>` : nothing}
      </button>
      <section id="panel" class="panel" part="panel" role="dialog" aria-label=${t('assistant.title')} data-state=${this.open ? 'open' : 'closed'} ?hidden=${!this.open && !this.closing} @keydown=${(e: KeyboardEvent) => this.key(e)}>
        <span class="trap" tabindex="0" @focus=${() => this.focusLast()}></span>
        <header class="top">
          <h2 class="title">${t('assistant.title')}</h2>
          <button type="button" class="ghost new" part="new-conversation" aria-label=${t('chat.new')} title=${t('chat.new')} @click=${() => this.chat?.newConversation()}>
            <span aria-hidden="true">＋ ${t('chat.new.short')}</span>
          </button>
          <a class="ghost to-console" part="to-console" href=${`${path}#/assistant`}>${t('assistant.console')} ↗</a>
          <button type="button" class="ghost close" part="close" aria-label=${t('assistant.close')} @click=${() => this.hide()}>
            <span aria-hidden="true">✕</span><span class="word"> ${t('assistant.close')}</span>
          </button>
        </header>
        <vetoable-chat heading-level="3" console-path=${path} base-url=${this.baseUrl ?? nothing} theme=${this.theme ?? nothing} @vetoable-chat-update=${(e: CustomEvent<ChatUpdate>) => this.onUpdate(e.detail)}></vetoable-chat>
        <span class="trap" tabindex="0" @focus=${() => this.renderRoot.querySelector<HTMLElement>('.to-console')?.focus({ preventScroll: true })}></span>
      </section>`;
  }
}

define('vetoable-assistant', VetoableAssistant);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-assistant': VetoableAssistant;
  }
}
