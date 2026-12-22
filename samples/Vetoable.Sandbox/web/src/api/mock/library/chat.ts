// The staff chat (design §19) in the mock: conversations bound to the person who started them, a retry with the same
// clientMessageId answers the same messages, and the assistant's reply is an honest scripted one - in this demo it works
// in the shop's customer chat, not here - with links to the changes waiting for this person.
import type { components } from '@vetoable/client';
import type { MockStore } from '../store';
import { answer, page, type Person, type Req } from './http';
import { AGENT_ID } from './runs';

type S = components['schemas'];

export const STAFF_CHAT_REPLY =
  "This is a demo, and I'm its scripted assistant: I work in the shop's customer chat, where a complaint makes me propose a refund for a person to approve. I can't do anything from this chat.";

interface Conv {
  id: string;
  owner: Person;
  createdAtUtc: string;
  messages: S['ChatMessageView'][];
  turns: Map<string, S['ChatMessageView'][]>;
}

const conversations = new WeakMap<MockStore, Map<string, Conv>>();
let counter = 0;

function all(st: MockStore): Map<string, Conv> {
  let m = conversations.get(st);
  if (!m) conversations.set(st, (m = new Map()));
  return m;
}

const part = (kind: S['ChatPart']['kind'], over: Partial<S['ChatPart']>): S['ChatPart'] => ({
  kind,
  text: null,
  changeSetId: null,
  name: null,
  summary: null,
  requestId: null,
  status: null,
  ...over,
});

export function startConversation(r: Req): Response {
  const id = `conv-${r.st.cell}-${++counter}-${Math.random().toString(36).slice(2, 10)}`;
  const conv: Conv = { id, owner: r.me, createdAtUtc: r.st.iso(), messages: [], turns: new Map() };
  all(r.st).set(id, conv);
  return answer({ id, audience: 'staff', agent: AGENT_ID, createdAtUtc: conv.createdAtUtc, isTrial: false } satisfies S['Conversation'], 201);
}

/** My conversations, newest first (ADR 0016 §22): never anyone else's. */
export function listConversations(r: Req): Response {
  const own = [...all(r.st).values()].filter((c) => c.owner === r.me).reverse();
  const items = own.map((c) => {
    const first = c.messages.find((m) => m.role === 'me')?.parts.find((p) => p.kind === 'text')?.text?.trim() ?? '';
    return {
      id: c.id,
      createdAtUtc: c.createdAtUtc,
      updatedAtUtc: c.messages.at(-1)?.atUtc ?? c.createdAtUtc,
      title: first.length <= 80 ? first : `${first.slice(0, 79).trimEnd()}…`,
    } satisfies S['ConversationSummary'];
  });
  return answer(page(r, items) satisfies S['ConversationPage']);
}

/** Only its own person; anyone else 404 (the id is not guessable, and not theirs). */
function mine(r: Req, id: string): Conv {
  const c = all(r.st).get(id);
  if (!c || c.owner !== r.me) throw r.st.problem(404, 'There is no such conversation.');
  return c;
}

export function listMessages(r: Req, id: string): Response {
  return answer(page(r, mine(r, id).messages) satisfies S['ChatMessagePage']);
}

export function sendMessage(r: Req, id: string, waitingForMe: () => string[]): Response {
  const conv = mine(r, id);
  const body = (r.body ?? {}) as { clientMessageId?: unknown; text?: unknown };
  const cid = typeof body.clientMessageId === 'string' ? body.clientMessageId : '';
  const text = typeof body.text === 'string' ? body.text : '';
  if (cid.length < 1 || cid.length > 100) throw r.st.problem(400, 'clientMessageId is 1 to 100 characters.');
  if (text.trim().length < 1 || text.length > 4000) throw r.st.problem(400, 'A message is 1 to 4000 characters.');
  const again = conv.turns.get(cid);
  if (again) return answer({ messages: again } satisfies S['ChatTurn']);
  const at = r.st.iso();
  const n = conv.messages.length;
  const waiting = waitingForMe().slice(0, 3);
  const turn: S['ChatMessageView'][] = [
    { id: `${conv.id}-m${n + 1}`, role: 'me', atUtc: at, parts: [part('text', { text })], clientMessageId: cid },
    {
      id: `${conv.id}-m${n + 2}`,
      role: 'assistant',
      atUtc: at,
      parts: [
        part('text', { text: STAFF_CHAT_REPLY }),
        ...(waiting.length ? [part('notice', { text: waiting.length === 1 ? 'This change waits for you:' : 'These changes wait for you:' })] : []),
        ...waiting.map((changeSetId) => part('change-ref', { changeSetId })),
      ],
      clientMessageId: null,
    },
  ];
  conv.messages.push(...turn);
  conv.turns.set(cid, turn);
  return answer({ messages: turn } satisfies S['ChatTurn']);
}
