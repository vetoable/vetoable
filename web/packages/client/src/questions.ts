// Questions about a suggestion (ADR 0023): the thread, and asking. Asking is one write and synchronous, like a chat message:
// the answer (or its failure) comes back as the turn; the same client id again answers the same turn and runs nothing.
// An answer is plain text - the client hands it over as a string and the windows draw it as text, never as HTML or markdown.
import type { Core } from './core.js';
import { arr, get, normalizePage, normalizeStatus, str, strOrNull } from './normalize.js';
import { endpoints } from './endpoints.js';
import type { Page, StatusWord } from './types.js';

export type AnswerState = 'answered' | 'answering' | 'failed' | 'interrupted' | 'hidden-for-you';

/** One thing the answer read: a tool, the entity and key it looked at, and a field and value when it read one. */
export interface QuestionFact {
  tool: string;
  entity: string;
  key: string | null;
  field: string | null;
  value: string | null;
  /** The card's words for them (rehearsal 3): "Catalog item", "Available stock", "Adventurer GPS Watch"; null when not sent. */
  entityLabel: string | null;
  fieldLabel: string | null;
  recordName: string | null;
}

export interface QuestionTurn {
  id: string;
  seq: number;
  askedBy: string;
  askedByName: string;
  askedAt: string;
  /** The suggestion's status when it was asked, in the windows' words ("waiting"). */
  statusAtAsk: StatusWord;
  text: string;
  /** Plain text and the facts it cites; null unless answerState is answered. */
  answer: { text: string; facts: QuestionFact[] } | null;
  answerState: AnswerState;
}

const STATES: readonly AnswerState[] = ['answered', 'answering', 'failed', 'interrupted', 'hidden-for-you'];

/** Text exactly as sent: no trimming, no changing (it is drawn as text). */
const raw = (v: unknown): string => (typeof v === 'string' ? v : '');

function fact(v: unknown): QuestionFact {
  const value = get(v, 'value');
  return {
    tool: str(get(v, 'tool')),
    entity: str(get(v, 'entity')),
    key: strOrNull(get(v, 'key')),
    field: strOrNull(get(v, 'field')),
    value: typeof value === 'string' || typeof value === 'number' || typeof value === 'boolean' ? String(value) : null,
    entityLabel: strOrNull(get(v, 'entityLabel')),
    fieldLabel: strOrNull(get(v, 'fieldLabel')),
    recordName: strOrNull(get(v, 'recordName')),
  };
}

export function normalizeQuestionTurn(v: unknown): QuestionTurn {
  const state = str(get(v, 'answerState')) as AnswerState;
  const answer = get(v, 'answer');
  const answered = answer !== null && answer !== undefined && typeof answer === 'object';
  return {
    id: str(get(v, 'id')),
    seq: Number(get(v, 'seq')) || 0,
    askedBy: str(get(v, 'askedBy')),
    askedByName: str(get(v, 'askedByName')) || str(get(v, 'askedBy')),
    askedAt: str(get(v, 'askedAtUtc')),
    statusAtAsk: normalizeStatus(get(v, 'statusAtAsk')),
    text: raw(get(v, 'text')),
    answer: answered ? { text: raw(get(answer, 'text')), facts: arr(get(answer, 'facts')).map(fact) } : null,
    // An unknown word is not an answer: it reads as one that did not come.
    answerState: STATES.includes(state) ? state : 'interrupted',
  };
}

/** A page of the thread, oldest first, each turn as this person may read it. 404: not this person's, or the feature is off. */
export async function listQuestions(core: Core, id: string, page: { cursor?: string | null; limit?: number } = {}): Promise<Page<QuestionTurn>> {
  const { body } = await core.transport.send(endpoints.listQuestions, { params: { id }, query: { cursor: page.cursor ?? undefined, limit: page.limit } });
  return normalizePage(body, normalizeQuestionTurn);
}

/** Asks; answers when the assistant has. 409 decided · 429 limit · 503 the assistant is not available (nothing stored). */
export async function askQuestion(core: Core, id: string, questionId: string, text: string): Promise<QuestionTurn> {
  const { body } = await core.transport.send(endpoints.askQuestion, { params: { id }, body: { id: questionId, text } });
  return normalizeQuestionTurn(body);
}
