// The staff chat's requests. A person's message
// is one write: it starts the conversation when there is none yet, then sends - so one click (the gesture guard allows one
// write per click) is one message. A retry with the same clientMessageId answers the same messages and runs nothing.
import type { Core } from './core.js';
import { arr, get, normalizePage, str, strOrNull } from './normalize.js';
import { type ChatMessage, type ChatPart, type Conversation } from './shapes.js';
import { endpoints } from './endpoints.js';
import type { Page } from './types.js';

/** Text exactly as sent. */
const raw = (v: unknown): string | null => (typeof v === 'string' ? v : null);

export function normalizeConversation(v: unknown): Conversation {
  return { id: str(get(v, 'id')), audience: str(get(v, 'audience'), 'staff'), agent: str(get(v, 'agent')), createdAt: str(get(v, 'createdAtUtc')) };
}

export function normalizeChatPart(v: unknown): ChatPart {
  return {
    kind: str(get(v, 'kind'), 'text'),
    text: raw(get(v, 'text')),
    changeSetId: strOrNull(get(v, 'changeSetId')),
    name: strOrNull(get(v, 'name')),
    summary: raw(get(v, 'summary')),
    requestId: strOrNull(get(v, 'requestId')),
    status: strOrNull(get(v, 'status')),
  };
}

export function normalizeChatMessage(v: unknown): ChatMessage {
  return {
    id: str(get(v, 'id')),
    role: str(get(v, 'role')) === 'me' ? 'me' : 'assistant',
    at: strOrNull(get(v, 'atUtc')),
    parts: arr(get(v, 'parts')).map(normalizeChatPart),
    clientMessageId: strOrNull(get(v, 'clientMessageId')),
  };
}

/** One of my conversations, newest first (ADR 0016 §22). */
export interface ConversationSummary {
  id: string;
  createdAt: string | null;
  updatedAt: string | null;
  /** Its title as the server writes it (the person's first words), or null. */
  title: string | null;
}

/** My conversations with the built-in agent, newest first (GET /agents/chat/conversations). 403: not staff. */
export async function listConversations(core: Core, limit = 20): Promise<ConversationSummary[]> {
  const { body } = await core.transport.send(endpoints.listConversations, { query: { limit } });
  return arr(get(body, 'items')).map((v) => ({
    id: str(get(v, 'id')),
    createdAt: strOrNull(get(v, 'createdAtUtc')),
    updatedAt: strOrNull(get(v, 'updatedAtUtc')),
    title: strOrNull(get(v, 'title')),
  })).filter((c) => c.id !== '');
}

export async function startConversation(core: Core): Promise<Conversation> {
  const { body } = await core.transport.send(endpoints.startConversation);
  return normalizeConversation(body);
}

/** A page of the conversation's messages, oldest first. 404: not this person's conversation. */
export async function listChatMessages(core: Core, id: string, page: { cursor?: string | null; limit?: number } = {}): Promise<Page<ChatMessage>> {
  const { body } = await core.transport.send(endpoints.listMessages, { params: { id }, query: { cursor: page.cursor ?? undefined, limit: page.limit } });
  return normalizePage(body, normalizeChatMessage);
}

export interface ChatTurn {
  /** The conversation the message went to (started now when none was given). */
  conversation: Conversation | null;
  conversationId: string;
  /** The person's message and the agent's answer. */
  messages: ChatMessage[];
}

/** One person's message; starts the conversation first when conversationId is null. */
export async function sendChatMessage(core: Core, conversationId: string | null, text: string, clientMessageId: string): Promise<ChatTurn> {
  const conversation = conversationId ? null : await startConversation(core);
  const id = conversationId ?? conversation!.id;
  const { body } = await core.transport.send(endpoints.sendMessage, { params: { id }, body: { clientMessageId, text } });
  return { conversation, conversationId: id, messages: arr(get(body, 'messages')).map(normalizeChatMessage) };
}
