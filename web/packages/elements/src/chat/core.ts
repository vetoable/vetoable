// The chat core (design §19): the lane of messages, the composer, sending, "the assistant is working…", retry, errors and
// the conversation's history. It is the same for the staff chat and, later, the customer chat; what differs is which part
// kinds a window registers (this.parts) and its header. It imports nothing from the staff windows (a test reads the
// imports). A message is sent only from the person's own Enter, Send or Send again (U10), one write per gesture; a retry
// re-sends the same clientMessageId, so the server answers the same turn and runs nothing twice.
import { html, nothing, type PropertyDeclarations, type TemplateResult } from 'lit';
import { ApiError, withGesture, type ChatMessage, type ChatTurn } from '@vetoable/client';
import { VetoableElement } from '../base.js';
import type { MessageKey } from '../messages.js';
import type { PartRenderer } from './parts-safe.js';

/** A message on its way, or one that failed and may be sent again as it was. */
interface Outgoing {
  clientMessageId: string;
  text: string;
  error: string | null;
}

const MAX_TEXT = 4000;
const HISTORY_PAGES = 20;
const newId = () => (typeof crypto !== 'undefined' && 'randomUUID' in crypto ? crypto.randomUUID() : `m-${Date.now()}-${Math.random().toString(36).slice(2)}`);

export abstract class ChatCore extends VetoableElement {
  static override properties: PropertyDeclarations = {
    conversationId: { attribute: 'conversation-id', reflect: true },
    messages: { state: true },
    outgoing: { state: true },
    sending: { state: true },
    loading: { state: true },
    error: { state: true },
  };

  /** The conversation to continue; set by the window when the first message starts one (vetoable-conversation). */
  declare conversationId: string | null;
  declare protected messages: ChatMessage[];
  declare protected outgoing: Outgoing | null;
  declare protected sending: boolean;
  declare protected loading: boolean;
  declare protected error: string | null;

  /** The part kinds this window draws; any other kind is not drawn. */
  protected abstract readonly parts: Readonly<Record<string, PartRenderer>>;
  protected abstract renderHeader(): TemplateResult | typeof nothing;

  /** The quiet "New conversation" action for a header: the words, an icon with its name on a phone. */
  protected newConversationButton(): TemplateResult {
    return html`<button type="button" class="linkish new" part="new-conversation" aria-label=${this.t('chat.new')} ?disabled=${this.sending} @click=${() => this.startOver()}>
      <span class="icon" aria-hidden="true">＋</span><span class="word">${this.t('chat.new')}</span>
    </button>`;
  }

  /** The Enter hint shows on keyboard focus only (a click into the box does not need it). */
  private pointer = false;
  /** Why this chat may not be used now (the server said so), or null. */
  protected get closed(): string | null {
    return null;
  }

  private draft = '';
  /**
   * Where the lane goes after the next render: to the end (history read, a message on its way), to the start of the new
   * assistant turn (an answer came: its start at the top, the person's message above it whole, never cut), or nowhere.
   */
  private laneTo: 'end' | 'turn' | null = 'end';

  constructor() {
    super();
    this.conversationId = null;
    this.messages = [];
    this.outgoing = null;
    this.sending = false;
    this.loading = false;
    this.error = null;
  }

  override connectedCallback(): void {
    super.connectedCallback();
    if (this.conversationId) void this.loadHistory(this.conversationId);
    else void this.current();
  }

  /**
   * The current conversation (ADR 0016 §22): the person's newest on the server - the same thread here, in the console and
   * in the assistant on every page - else, on a server without that list yet, this tab's.
   */
  private async current(): Promise<void> {
    // This tab's conversation as it is now, before waiting for the server: whatever is written meanwhile (another
    // window of this origin) is not this element's.
    const tab = this.remembered();
    let newest: string | null | undefined;
    try {
      newest = (await this.api.listConversations(1))[0]?.id ?? null;
    } catch (e) {
      if (!(e instanceof ApiError && e.status === 404)) {
        // Signed out, or the server failed: say so - never an old thread instead of the person's current one. Not staff
        // (403) is said once already, by the chat itself (closed).
        if (!(e instanceof ApiError && e.status === 403)) this.error = this.errorText(e).text;
        return;
      }
      newest = undefined; // no list on this server: this tab's conversation
    }
    if (this.conversationId) return; // one was set meanwhile (the host, or a first message)
    const id = newest === undefined ? tab : newest;
    if (!id) return;
    this.conversationId = id;
    this.remember(id);
    void this.loadHistory(id);
  }

  /** What the conversation holds now, for a shell around the chat (vetoable-chat-update): answers and suggestions. */
  private announceUpdate(): void {
    const ai = this.messages.filter((m) => m.role !== 'me');
    const changeIds = [...new Set(ai.flatMap((m) => m.parts).filter((p) => p.kind === 'change-ref' && p.changeSetId).map((p) => p.changeSetId!))];
    this.emit('vetoable-chat-update', { conversationId: this.conversationId, answers: ai.length, changeIds });
  }

  // ---- the conversation id lives in the tab, per server (sessionStorage), and with the host (vetoable-conversation) ---

  private get storageKey(): string {
    return `vetoable-chat:${this.api.baseUrl}`;
  }

  private remembered(): string | null {
    try {
      return sessionStorage.getItem(this.storageKey);
    } catch {
      return null;
    }
  }

  private remember(id: string | null): void {
    try {
      if (id) sessionStorage.setItem(this.storageKey, id);
      else sessionStorage.removeItem(this.storageKey);
    } catch {
      /* storage off: the host keeps it through the event */
    }
  }

  /** Read the whole conversation (a read: no gesture), page by page up to a limit. */
  async loadHistory(id: string): Promise<void> {
    this.loading = true;
    this.error = null;
    try {
      let cursor: string | null = null;
      const all: ChatMessage[] = [];
      for (let i = 0; i < HISTORY_PAGES; i++) {
        const page = await this.api.listChatMessages(id, { cursor, limit: 100 });
        all.push(...page.items);
        cursor = page.next;
        if (!cursor) break;
      }
      if (id === this.conversationId) {
        this.messages = all;
        this.laneTo = 'end';
        this.announceUpdate();
      }
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) this.forget();
      else this.error = this.errorText(e).text;
    } finally {
      this.loading = false;
    }
  }

  /** A new conversation starts with the next message. */
  private forget(): void {
    this.conversationId = null;
    this.messages = [];
    this.laneTo = 'end';
    this.remember(null);
  }

  // ---- sending ---------------------------------------------------------------------------------------------------

  /** The person's Enter in the box, or a click on Send (a submit is never a gesture: see the guard). */
  private submit(e: Event): void {
    if (e instanceof KeyboardEvent && (e.key !== 'Enter' || e.shiftKey || e.isComposing)) return;
    e.preventDefault();
    const text = this.draft.trim();
    if (!text || this.sending || this.closed) return;
    if (text.length > MAX_TEXT) {
      this.error = this.t('chat.error.too-long');
      return;
    }
    // The same text after a failure is the same message: it keeps its id, so the server never runs it twice.
    const again = this.outgoing?.error && this.outgoing.text === text;
    this.deliver(e, again ? { ...this.outgoing!, error: null } : { clientMessageId: newId(), text, error: null });
  }

  /** Send again, exactly as it was (same clientMessageId). */
  private retry(e: Event): void {
    if (this.outgoing && !this.sending) this.deliver(e, { ...this.outgoing, error: null });
  }

  /** The one write, inside the gesture that asked for it; the call starts before any await (U10). */
  private deliver(e: Event, out: Outgoing): void {
    this.outgoing = out;
    this.sending = true;
    this.laneTo = 'end'; // the person's message and "Working…" in view
    this.error = null;
    let call: Promise<ChatTurn>;
    try {
      call = withGesture(e, () => this.api.sendChatMessage(this.conversationId, out.text, out.clientMessageId));
    } catch (err) {
      call = Promise.reject(err);
    }
    call.then(
      (turn) => this.received(turn, out),
      (err: unknown) => this.failed(err, out),
    ).finally(() => {
      this.sending = false;
    });
  }

  private received(turn: ChatTurn, out: Outgoing): void {
    if (turn.conversation || turn.conversationId !== this.conversationId) {
      this.conversationId = turn.conversationId;
      this.remember(turn.conversationId);
      this.emit('vetoable-conversation', { conversationId: turn.conversationId });
    }
    const seen = new Set(this.messages.map((m) => m.id));
    this.messages = [...this.messages, ...turn.messages.filter((m) => !seen.has(m.id))];
    this.laneTo = 'turn';
    this.announceUpdate();
    this.outgoing = null;
    this.draft = '';
    const box = this.renderRoot.querySelector<HTMLTextAreaElement>('textarea');
    if (box) box.value = '';
    this.emit('vetoable-message-sent', { conversationId: turn.conversationId, clientMessageId: out.clientMessageId });
  }

  private failed(err: unknown, out: Outgoing): void {
    let text: string;
    if (err instanceof ApiError && ['conflict', 'rate-limited', 'too-many-requests', 'unavailable', 'forbidden', 'not-found'].includes(err.code)) {
      const code = err.code === 'too-many-requests' ? 'rate-limited' : err.code;
      text = this.t(`chat.error.${code}` as MessageKey);
      this.emit('vetoable-error', { code: err.code, status: err.status, traceId: err.traceId });
      // The conversation is gone: the same message, sent again, starts a new one.
      if (err.code === 'not-found') this.forget();
    } else text = this.errorText(err).text;
    this.outgoing = { ...out, error: text };
  }

  /** A new conversation (the next message starts it); nothing is written now. */
  newConversation(): void {
    this.startOver();
  }

  private startOver(): void {
    this.forget();
    this.outgoing = null;
    this.error = null;
  }

  // ---- render ----------------------------------------------------------------------------------------------------

  protected override updated(): void {
    const lane = this.renderRoot.querySelector<HTMLElement>('.lane');
    const to = this.laneTo;
    // A new turn is placed once the "Working…" line under it is gone: its going would move the turn down again.
    if (!lane || !to || (to === 'turn' && this.sending)) return;
    this.laneTo = null;
    const spacer = lane.querySelector<HTMLElement>(':scope > .spacer');
    spacer?.removeAttribute('style'); // no room kept: no style attribute either (a strict style-src host)
    const turn = to === 'turn' ? this.newTurn(lane) : null;
    if (!turn) {
      lane.scrollTop = lane.scrollHeight;
      return;
    }
    // The turn's start at the top, a breath above it (less than the gap, so the person's message stays whole above).
    const gap = parseFloat(getComputedStyle(lane).rowGap) || 16;
    const top = Math.max(0, turn.getBoundingClientRect().top - lane.getBoundingClientRect().top + lane.scrollTop - Math.min(8, gap / 2));
    // A short answer at the end of the lane: room below it, so its start can still sit at the top.
    const short = top + lane.clientHeight - lane.scrollHeight;
    if (spacer && short > 0) spacer.style.height = `${Math.ceil(short)}px`;
    lane.scrollTop = top;
  }

  /** The assistant's turn that just came: what follows the person's last message. */
  private newTurn(lane: HTMLElement): HTMLElement | null {
    const mine = [...lane.querySelectorAll<HTMLElement>(':scope > [data-role=me]')];
    const next = mine.at(-1)?.nextElementSibling as HTMLElement | null | undefined;
    return next && next.getAttribute('data-role') !== 'me' && !next.classList.contains('spacer') ? next : null;
  }

  /**
   * One assistant turn: the assistant's messages between two of the person's. By default each message as it came; the
   * staff chat draws the turn as one block in a fixed order (spec §4).
   */
  protected renderTurn(messages: ChatMessage[]): unknown {
    return messages.map((m) => this.message(m));
  }

  /** While a message is on its way: the assistant is working. */
  protected renderPending(): unknown {
    return html`<div class="quiet thinking" part="status">${this.t('chat.thinking')}</div>`;
  }

  /** The person's messages one by one; the assistant's between them as turns. */
  private turns(): unknown[] {
    const out: unknown[] = [];
    let turn: ChatMessage[] = [];
    const flush = () => {
      if (turn.length > 0) out.push(this.renderTurn(turn));
      turn = [];
    };
    for (const m of this.messages) {
      if (m.role === 'me') {
        flush();
        out.push(this.message(m));
      } else turn.push(m);
    }
    flush();
    return out;
  }

  protected message(m: ChatMessage): unknown {
    const ctx = { t: this.t.bind(this), message: m };
    // The AI's words first, then its steps as chips, then a proposal's card (spec §4); a person's parts as they came.
    const order = (k: string) => (m.role === 'me' ? 0 : k === 'step' ? 1 : k === 'change-ref' ? 2 : 0);
    const parts = [...m.parts].sort((a, b) => order(a.kind) - order(b.kind));
    const drawn = parts.map((p) => this.parts[p.kind]?.(p, ctx) ?? nothing);
    const who = m.role === 'me' ? this.t('chat.you') : this.t('chat.assistant');
    if (m.role === 'me')
      return html`<div class="msg" data-role="me" part="message bubble-me"><span class="vh">${who}: </span>${drawn}</div>`;
    // The AI: its ✦ mark, then its words in the serif voice, its steps as chips, a proposal as the compact card.
    return html`<div class="msg" data-role=${m.role} part="message bubble-ai">
      <span class="mark" role="img" aria-label=${this.t('ai.badge.label')}>✦</span>
      <div class="said"><span class="vh">${who}: </span>${drawn}</div>
    </div>`;
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    const out = this.outgoing;
    return html`<section class="chat" part="chat" aria-label=${t('chat.title')}>
      ${this.renderHeader()}
      <div class="lane" role="log" aria-live="polite" aria-label=${t('chat.log')} aria-busy=${this.loading || this.sending ? 'true' : 'false'}>
        ${this.loading ? html`<div class="quiet">${t('chat.history')}</div>` : nothing}
        ${!this.loading && this.messages.length === 0 && !out ? html`<div class="quiet">${t('chat.empty')}</div>` : nothing}
        ${this.turns()}
        ${out
          ? html`<div class="msg" data-role="me" data-state=${out.error ? 'failed' : 'sending'} part="message bubble-me">
              <p class="text">${out.text}</p>
              ${out.error
                ? html`<p class="failed" role="alert">${t('chat.not-sent')} ${out.error}</p>
                    <button type="button" class="btn" part="button" data-action="sendChatMessage" ?disabled=${this.sending} @click=${(e: Event) => this.retry(e)}>
                      ${t('chat.retry')}
                    </button>`
                : nothing}
            </div>`
          : nothing}
        ${this.sending ? this.renderPending() : nothing}
        <div class="spacer" aria-hidden="true"></div>
      </div>
      ${this.error ? html`<p class="failed" role="alert">${this.error}</p>` : nothing}
      ${this.closed ? html`<p class="failed" role="status">${this.closed}</p>` : nothing}
      <form class="composer" part="composer" @submit=${(e: SubmitEvent) => e.preventDefault()}>
        <label class="vh" for="msg">${t('chat.input')}</label>
        <div class="input-row" part="input-row">
          <textarea
            id="msg"
            rows="2"
            maxlength=${MAX_TEXT}
            data-action="sendChatMessage"
            placeholder=${t('chat.placeholder')}
            aria-describedby="hint"
            ?disabled=${this.connection === 'offline' || !!this.closed}
            @pointerdown=${() => (this.pointer = true)}
            @focus=${(e: FocusEvent) => {
              (e.target as HTMLElement).toggleAttribute('data-keyboard', !this.pointer);
              this.pointer = false;
            }}
            @blur=${(e: FocusEvent) => (e.target as HTMLElement).removeAttribute('data-keyboard')}
            @input=${(e: InputEvent) => (this.draft = (e.target as HTMLTextAreaElement).value)}
            @keydown=${(e: KeyboardEvent) => this.submit(e)}
          ></textarea>
          <button type="button" class="send" part="send button-primary" data-action="sendChatMessage" aria-label=${this.sending ? t('chat.sending') : t('chat.send')} ?disabled=${this.sending || this.connection === 'offline' || !!this.closed} @click=${(e: Event) => this.submit(e)}>
            <span aria-hidden="true">↑</span>
          </button>
        </div>
        <p id="hint" class="hint" part="hint">${t('chat.hint')}</p>
      </form>
    </section>`;
  }
}
