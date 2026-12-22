// ADR 0023 on the client: the turn as the server sends it, the thread read, asking as one guarded write with the client's id,
// the 'question' event of the stream, and the shapes held to the spec.
import { describe, expect, it, vi } from 'vitest';
import spec from '../../../../openapi/vetoable.json';
import { VetoableClient } from '../src/client.js';
import { guardWrites, NoGestureError } from '../src/gesture.js';
import { normalizeQuestionTurn } from '../src/questions.js';
import { parseStreamEvent } from '../src/normalize.js';
import { ApiError } from '../src/http.js';
import { ID, fakeFetch, json, problem, wireChange } from './fixtures.js';
import { questionPage, turn } from './questions-fixtures.js';
import { check } from './schema.js';

describe('the shapes of questions', () => {
  const s = spec.components.schemas;
  it('fixtures are valid answers of the spec', () => {
    expect(check(spec, s.QuestionTurn, turn())).toEqual([]);
    expect(check(spec, s.QuestionPage, questionPage())).toEqual([]);
    for (const answerState of ['answering', 'failed', 'interrupted', 'hidden-for-you']) expect(check(spec, s.QuestionTurn, turn({ answerState, answer: null }))).toEqual([]);
    expect(check(spec, s.QuestionTurn, turn({ answerState: 'answered', statusAtAsk: 'Merged' }))).not.toEqual([]);
    expect(check(spec, s.PersonChangeSet, wireChange({ canAsk: true, questionCount: 2 }))).toEqual([]);
    expect(check(spec, s.StreamQuestionEvent, { changeSetId: ID, seq: 42 })).toEqual([]);
  });

  it('a turn reads as the windows use it; the answer is a string, kept as it came', () => {
    const hostile = 'See <a href="https://x.test">this</a> and [that](https://y.test) <button>Approve</button>';
    const t = normalizeQuestionTurn(turn({ answer: { text: hostile, facts: [{ tool: 'get', entity: 'Order', key: '1', field: null, value: null }] } }));
    expect(t.answer!.text).toBe(hostile);
    expect(t).toMatchObject({ askedByName: 'Nora', statusAtAsk: 'waiting', answerState: 'answered' });
    expect(t.answer!.facts[0]).toEqual({ tool: 'get', entity: 'Order', key: '1', field: null, value: null, entityLabel: null, fieldLabel: null, recordName: null });
    // An unknown state is no answer; a missing answer is null.
    expect(normalizeQuestionTurn(turn({ answerState: 'weird', answer: null }))).toMatchObject({ answerState: 'interrupted', answer: null });
  });

  it('the card carries canAsk and questionCount, a decision its askedQuestions', async () => {
    const f = fakeFetch(() =>
      json(wireChange({ canAsk: true, questionCount: 2, decisions: [{ approverId: 'nora', approverName: 'Nora', decision: 'Approve', atUtc: '2026-12-14T10:00:00Z', reason: null, askedQuestions: 2, selfApprovalInDevelopment: false }] })),
    );
    const c = await new VetoableClient({ fetch: f }).getChangeSet(ID);
    expect(c).toMatchObject({ canAsk: true, questionCount: 2 });
    expect(c.decisions[0]!.askedQuestions).toBe(2);
  });

  it("the stream's question event carries the change and no text", () => {
    expect(parseStreamEvent('question', '17', JSON.stringify({ changeSetId: ID, seq: 17 }))).toEqual({ kind: 'question', seq: 17, changeSetId: ID });
    expect(parseStreamEvent('question', '17', '{}')).toBeNull();
  });
});

describe('listing and asking', () => {
  it('lists a change\'s questions (a read) with the cursor, and asks with the client id (a guarded write with the CSRF header)', async () => {
    const f = fakeFetch((req) => (req.method === 'GET' ? json(questionPage()) : json(turn({ id: String((req.body as { id: string }).id) }))));
    const client = new VetoableClient({ fetch: f });
    const api = guardWrites(client);
    const page = await api.listQuestions(ID, { cursor: 'c1', limit: 50 });
    expect(page.items).toHaveLength(1);
    expect(f.calls[0]!.url.pathname).toBe(`/vetoable/changesets/${ID}/questions`);
    expect(f.calls[0]!.url.searchParams.get('cursor')).toBe('c1');
    // Asking needs a click: nobody asks on their own.
    await expect(api.askQuestion(ID, 'q1', 'why?')).rejects.toBeInstanceOf(NoGestureError);
    expect(f.calls).toHaveLength(1);
    const t = await client.askQuestion(ID, 'q1', 'why?');
    expect(t.id).toBe('q1');
    expect(f.calls[1]!.method).toBe('POST');
    expect(f.calls[1]!.headers.get('X-Vetoable-Request')).toBe('1');
    expect(f.calls[1]!.body).toEqual({ id: 'q1', text: 'why?' });
  });

  it('409, 429 and 503 reach the caller as ApiErrors with their status', async () => {
    for (const status of [409, 429, 503]) {
      const client = new VetoableClient({ fetch: fakeFetch(() => problem(status, 'x')) });
      const e = await client.askQuestion(ID, 'q', 't').catch((x: unknown) => x);
      expect(e).toBeInstanceOf(ApiError);
      expect((e as ApiError).status).toBe(status);
    }
  });

  it('a question event re-reads the change a window shows, and tells the listeners the id', async () => {
    const reads = vi.fn();
    const f = fakeFetch((req) => {
      if (req.url.pathname === '/vetoable/meta') return json({ apiVersion: '1', features: { events: true } });
      if (req.url.pathname === `/vetoable/changesets/${ID}`) reads();
      return json(wireChange({ questionCount: 1 }));
    });
    let emit: (name: string, data: string, id: string) => void = () => undefined;
    const client = new VetoableClient({
      fetch: f,
      pollMs: 3_600_000,
      eventSource: () => {
        const l = new Map<string, (ev: MessageEvent) => void>();
        emit = (name, data, id) => l.get(name)?.({ data, lastEventId: id } as MessageEvent);
        return { readyState: 1, onopen: null, onerror: null, addEventListener: (n, fn) => void l.set(n, fn), close: () => undefined };
      },
    });
    const heard: string[] = [];
    const stopWatching = client.watch(ID, () => undefined);
    const stopAsking = client.onQuestion((id) => heard.push(id));
    await vi.waitFor(() => expect(emit).not.toBeUndefined());
    await vi.waitFor(() => expect(f.calls.some((c) => c.url.pathname === '/vetoable/meta')).toBe(true));
    await new Promise((r) => setTimeout(r, 50));
    const before = reads.mock.calls.length;
    emit('question', JSON.stringify({ changeSetId: ID, seq: 9 }), '9');
    await vi.waitFor(() => expect(heard).toEqual([ID]));
    await vi.waitFor(() => expect(reads.mock.calls.length).toBeGreaterThan(before));
    stopAsking();
    stopWatching();
    client.close();
  });
});
