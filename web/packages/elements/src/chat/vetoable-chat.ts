// <vetoable-chat>: the staff chat (design §19) - a person talks to the built-in assistant, which acts for them. The chat
// core plus the staff part renderers: a change the assistant asked for is the card in its compact form, a step a quiet
// line. The server picks the audience and the agent from who signed in; a customer is refused here (their chat is a
// separate window and bundle). Links to "what the assistant did" and "what it can see" are shown only when /meta says
// this server maps them - never guessed.
import { html, type PropertyDeclarations } from 'lit';
import { recordKeyParts, type ChatMessage, type Meta } from '@vetoable/client';
import { titleOf } from '../change/describe.js';
import { define } from '../base.js';
import { theme } from '../theme.js';
import { ChatCore } from './core.js';
import { safeParts } from './parts-safe.js';
import { staffParts } from './parts-staff.js';
import { chatStyles } from './styles.js';
import { staffTurn, type TurnContext } from './turn-staff.js';

export class VetoableChat extends ChatCore {
  static override styles = [theme, chatStyles];
  static override properties: PropertyDeclarations = {
    consolePath: { attribute: 'console-path' },
    meta: { state: true },
    expanded: { state: true },
    titles: { state: true },
  };

  /** The console, when this chat lives outside it (the assistant in the app): a card links to it - "Open in Inbox ↗". */
  declare consolePath: string | null;

  declare protected meta: Meta | null;
  /** The turns whose work is opened, by their first message's id. */
  declare protected expanded: ReadonlySet<string>;
  /** Proposals' card titles, read once, for a link chip in the AI's words. */
  declare protected titles: ReadonlyMap<string, string>;
  private asked = new Set<string>();
  protected readonly parts = { ...safeParts, ...staffParts };

  constructor() {
    super();
    this.meta = null;
    this.consolePath = null;
    this.expanded = new Set();
    this.titles = new Map();
  }

  private turnContext(key: string, live: boolean): TurnContext {
    return {
      t: this.t.bind(this),
      who: this.t('chat.assistant'),
      aiLabel: this.t('ai.badge.label'),
      live,
      expanded: this.expanded.has(key),
      toggle: () => {
        const next = new Set(this.expanded);
        if (!next.delete(key)) next.add(key);
        this.expanded = next;
      },
      title: (id) => this.cardTitle(id),
      open: (id) => this.openChange({ changeId: id }),
      inInbox: this.consolePath ? (id) => `${this.consolePath!.replace(/\/+$/, '')}#/inbox/${encodeURIComponent(id)}` : null,
    };
  }

  /** A proposal's title as its card shows it; read once (a read: no gesture), null until then. */
  private cardTitle(id: string): string | null {
    const known = this.titles.get(id);
    if (known !== undefined) return known;
    if (!this.asked.has(id)) {
      this.asked.add(id);
      this.api.getChangeSet(id).then(
        (c) => (this.titles = new Map(this.titles).set(id, titleOf(this.words, c, recordKeyParts))),
        () => undefined,
      );
    }
    return null;
  }

  protected override renderTurn(messages: ChatMessage[]) {
    return staffTurn(this.turnContext(messages[0]!.id, false), messages);
  }

  /** The turn on its way: its block already stands where the answer will be, with the live line in the answer's place. */
  protected override renderPending() {
    return staffTurn(this.turnContext('pending', true), []);
  }

  override connectedCallback(): void {
    super.connectedCallback();
    this.api.meta().then(
      (m) => (this.meta = m),
      () => (this.meta = null),
    );
  }

  /** The server says this person may not use the staff endpoints: the chat says so and does not offer to send. */
  protected override get closed(): string | null {
    return this.meta?.me && !this.meta.me.staff ? this.t('error.staff-only') : null;
  }

  /** The title only: the console's menu already leads to the assistant's runs and what it sees (product map §3). */
  protected renderHeader() {
    return html`<header class="head" part="chat-head">
      <div class="title" role="heading" aria-level=${this.level}>${this.t('chat.title')}</div>
      ${this.newConversationButton()}
    </header>`;
  }

}

define('vetoable-chat', VetoableChat);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-chat': VetoableChat;
  }
}
