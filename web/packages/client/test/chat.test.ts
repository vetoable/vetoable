// The staff chat's requests against openapi/vetoable.json.
import { describe, expect, it } from 'vitest';
import spec from '../../../../openapi/vetoable.json';
import { VetoableClient } from '../src/client.js';
import { ID, fakeFetch, json, problem } from './fixtures.js';
import { CONV, conversation, message, meta, part, turn } from './chat-fixtures.js';
import { check } from './schema.js';

const merged = spec;
const schema = (name: string) => ({ $ref: `#/components/schemas/${name}` });

const server = () =>
  fakeFetch((r) => {
    const p = r.url.pathname;
    if (p === '/vetoable/agents/chat/conversations' && r.method === 'POST') return json(conversation(), { status: 201 });
    if (p.endsWith('/messages') && r.method === 'POST') {
      const b = r.body as { text: string; clientMessageId: string };
      return json(turn(b.text, b.clientMessageId));
    }
    if (p.endsWith('/messages')) return json({ items: [message('m1', 'me', [part('text', { text: 'hello' })])], next: r.url.searchParams.get('cursor') ? null : 'p2' });
    if (p === '/vetoable/meta') return json(meta());
    return problem(404, 'not-found');
  });

describe('the staff chat', () => {
  it('fixtures are valid answers', () => {
    expect(check(merged, schema('Conversation'), conversation())).toEqual([]);
    expect(check(merged, schema('ChatTurn'), turn('hi', 'k1'))).toEqual([]);
    expect(check(merged, schema('ChatMessagePage'), { items: [message('m1', 'me', [part('text', { text: 'x' })])], next: null })).toEqual([]);
    expect(check(merged, schema('Meta'), meta())).toEqual([]);
    expect(check(merged, schema('ChatPart'), part('shout'))).not.toEqual([]);
  });

  it('the first message starts the conversation, then sends - CSRF on both, the body as E2 takes it', async () => {
    const fetch = server();
    const c = new VetoableClient({ fetch });
    const t = await c.sendChatMessage(null, 'Refund the napkins on 10249', 'k1');
    expect(t.conversation).toEqual({ id: CONV, audience: 'staff', agent: 'agent:assistant', createdAt: '2026-12-09T10:00:00Z' });
    expect(t.conversationId).toBe(CONV);
    expect(fetch.calls.map((r) => `${r.method} ${r.url.pathname}`)).toEqual([
      'POST /vetoable/agents/chat/conversations',
      `POST /vetoable/agents/chat/conversations/${CONV}/messages`,
    ]);
    for (const r of fetch.calls) expect(r.headers.get('X-Vetoable-Request')).toBe('1');
    expect(fetch.calls[1]!.body).toEqual({ clientMessageId: 'k1', text: 'Refund the napkins on 10249' });
    expect(check(merged, schema('SendMessageRequest'), fetch.calls[1]!.body)).toEqual([]);
    const [mine, answer] = t.messages;
    expect(mine).toMatchObject({ role: 'me', clientMessageId: 'k1', parts: [{ kind: 'text', text: 'Refund the napkins on 10249' }] });
    expect(answer!.parts.map((p) => p.kind)).toEqual(['step', 'text', 'change-ref', 'notice']);
    expect(answer!.parts[1]!.text).toBe('I asked for a refund of $86.40.\nPriya will look at it.');
    expect(answer!.parts[2]!.changeSetId).toBe(ID);
  });

  it('a known conversation: just the send; history in pages; meta as E2 writes it', async () => {
    const fetch = server();
    const c = new VetoableClient({ fetch });
    const t = await c.sendChatMessage(CONV, 'again', 'k2');
    expect(t.conversation).toBeNull();
    expect(fetch.calls).toHaveLength(1);
    const page = await c.listChatMessages(CONV, { limit: 50 });
    expect(page.next).toBe('p2');
    await c.listChatMessages(CONV, { cursor: page.next });
    expect(fetch.calls.at(-1)!.url.searchParams.get('cursor')).toBe('p2');
    expect(await c.meta()).toMatchObject({ me: { id: 'sam', kind: 'person', staff: true }, can: { administer: false } });
  });

  it('errors keep their code: busy (409), slow down (429 rate-limited), not mine (404)', async () => {
    for (const [status, code] of [[409, 'conflict'], [429, 'rate-limited'], [404, 'not-found']] as const) {
      const c = new VetoableClient({ fetch: fakeFetch(() => problem(status, code)) });
      await expect(c.sendChatMessage(CONV, 'x', 'k')).rejects.toMatchObject({ code });
    }
  });
});
