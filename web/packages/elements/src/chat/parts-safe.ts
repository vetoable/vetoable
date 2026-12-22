// Part renderers any audience may get (design §19): text, a notice, a request's status. They import nothing from the
// staff windows (change, runs, agents), so the customer chat's entry can take them without the card - a test reads the
// imports. A part kind a window does not register is not drawn at all.
import { html, type TemplateResult } from 'lit';
import type { ChatMessage, ChatPart } from '@vetoable/client';
import type { MessageKey, Params } from '../messages.js';
import { emphasis } from './emphasis.js';

export interface PartContext {
  t: (key: MessageKey, params?: Params) => string;
  message: ChatMessage;
}

export type PartRenderer = (part: ChatPart, ctx: PartContext) => TemplateResult;

export const safeParts: Readonly<Record<string, PartRenderer>> = {
  // A person's words as typed; the AI's with its emphasis drawn (never interpreted: no link, no HTML).
  text: (p, { message }) => html`<p class="text" part="chat-text">${message.role === 'me' ? (p.text ?? '') : emphasis(p.text ?? '')}</p>`,
  notice: (p) => html`<p class="notice" part="chat-notice">${p.text ?? ''}</p>`,
  'request-status': (p, { t }) =>
    html`<p class="notice" part="chat-request">${t('chat.request', { id: p.requestId ?? '', status: p.status ?? '' })}</p>`,
};
