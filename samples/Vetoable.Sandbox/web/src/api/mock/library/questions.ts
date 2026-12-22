// Questions about a suggestion in the mock (ADR 0023): a thread per change, asked while it waits, answered at once by a
// scripted explanation that cites the card's own numbers. Read-only: asking never changes the change.
import type { components } from '@vetoable/client';
import type { W } from '../data';
import type { MockStore } from '../store';
import { answer, nameOf, page, type Req } from './http';

type S = components['schemas'];

const threads = new WeakMap<MockStore, Map<string, S['QuestionTurn'][]>>();

function thread(st: MockStore, id: string): S['QuestionTurn'][] {
  let all = threads.get(st);
  if (!all) threads.set(st, (all = new Map()));
  let list = all.get(id);
  if (!list) all.set(id, (list = []));
  return list;
}

/** How many questions each person asked about this change: the card's counts. */
export function askedCounts(st: MockStore, id: string): Map<string, number> {
  const counts = new Map<string, number>();
  for (const t of thread(st, id)) counts.set(t.askedBy, (counts.get(t.askedBy) ?? 0) + 1);
  return counts;
}

export function listQuestions(r: Req, id: string): Response {
  r.st.card(id); // 404 for an unknown change
  return answer(page(r, thread(r.st, id)) satisfies S['QuestionPage']);
}

export function askQuestion(r: Req, id: string): Response {
  const card: W = r.st.card(id);
  const body = (r.body ?? {}) as { id?: unknown; text?: unknown };
  const qid = typeof body.id === 'string' ? body.id : '';
  const text = typeof body.text === 'string' ? body.text.trim() : '';
  if (!qid) throw r.st.problem(400, 'id is needed: a uuid the client makes.');
  if (text.length < 1 || text.length > 1000) throw r.st.problem(400, 'text is needed, 1 to 1000 characters.');
  const list = thread(r.st, id);
  const again = list.find((t) => t.id === qid);
  if (again) return answer(again satisfies S['QuestionTurn']);
  if (card.status !== 'waiting') throw r.st.problem(409, 'This suggestion is decided: questions are closed. The thread stays readable.');
  if (list.length >= 20) throw r.st.problem(429, 'This suggestion has 20 questions already; no more can be asked.', 'rate-limited');
  const turn: S['QuestionTurn'] = {
    id: qid,
    seq: list.length + 1,
    askedBy: r.me,
    askedByName: nameOf(r.me),
    askedAtUtc: r.st.iso(),
    statusAtAsk: 'Pending',
    text,
    answer: {
      // The sandbox has no model: a scripted explanation that reads one record, like the assistant would.
      text: `This suggestion is about order ${String(card.orderId)}. What will change above lists every value it writes; the decision is yours.`,
      facts: [{ tool: 'get', entity: 'Order', key: String(card.orderId), field: null, value: null }],
    },
    answerState: 'answered',
  };
  list.push(turn);
  return answer(turn satisfies S['QuestionTurn']);
}
