import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableChat } from '../src/chat/vetoable-chat.js';
import { $, $$, a11y, deepText, json, mount, problem, text, until, wireChange } from './helpers.js';
import { CONV, conversation, message, meta, part, turn } from '../../client/test/chat-fixtures.js';

type State = {
  start?: () => Response;
  send?: (body: { text: string; clientMessageId: string }) => Response;
  history?: (cursor: string | null) => Response;
  meta?: () => Response;
  list?: () => Response;
};
const sent: { text: string; clientMessageId: string }[] = [];
let starts = 0;

function chatServer(state: State) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/meta') return (state.meta ?? (() => json(meta())))();
      // My conversations: none, unless a test says otherwise - never another test's thread.
      if (u.pathname === '/vetoable/agents/chat/conversations' && (init?.method ?? 'GET') === 'GET') return (state.list ?? (() => json({ items: [], next: null })))();
      if (u.pathname === '/vetoable/agents/chat/conversations' && init?.method === 'POST') {
        starts++;
        return (state.start ?? (() => json(conversation(), { status: 201 })))();
      }
      if (u.pathname.endsWith('/messages') && init?.method === 'POST') {
        const b = JSON.parse(String(init.body)) as { text: string; clientMessageId: string };
        sent.push(b);
        return (state.send ?? ((x) => json(turn(x.text, x.clientMessageId))))(b);
      }
      if (u.pathname.endsWith('/messages')) return (state.history ?? (() => json({ items: [], next: null })))(u.searchParams.get('cursor'));
      return inner(i, init);
    }) as typeof fetch;
}

const chat = (state: State = {}, attrs = '', width?: number) =>
  mount<VetoableChat>(`<vetoable-chat ${attrs}></vetoable-chat>`, [wireChange()], { wrap: chatServer(state), width });

async function say(el: VetoableChat, words: string) {
  const box = $(el, 'textarea') as HTMLTextAreaElement;
  await userEvent.click(box);
  await userEvent.keyboard(words);
  await userEvent.keyboard('{Enter}');
}

beforeEach(() => {
  sent.length = 0;
  starts = 0;
  sessionStorage.clear();
});
afterEach(() => {
  document.body.replaceChildren();
  sessionStorage.clear();
});

describe('<vetoable-chat>: talking', () => {
  it('the first Enter starts the conversation and sends; the answer is drawn by part', async () => {
    const { el } = await chat();
    await until(() => $(el, 'textarea'));
    expect(text($(el, '.lane'))).toMatch(/Ask the assistant/);
    const started = vi.fn();
    el.addEventListener('vetoable-conversation', (e) => started((e as CustomEvent).detail));
    await say(el, 'Refund the napkins on 10249');
    await until(() => $$(el, '[part~=message]').length === 2 && $(el, '[data-state=done]')); // the answer, not the working block
    expect(starts).toBe(1);
    expect(sent).toEqual([{ text: 'Refund the napkins on 10249', clientMessageId: expect.any(String) }]);
    expect(started).toHaveBeenCalledWith({ conversationId: CONV });
    expect(el.getAttribute('conversation-id')).toBe(CONV);
    expect(sessionStorage.getItem('vetoable-chat:/vetoable')).toBe(CONV);
    const [mine, answer] = $$(el, '[part~=message]');
    expect(mine!.dataset.role).toBe('me');
    // The work is one quiet line; its tool chips only when opened (spec §4).
    expect(answer!.querySelector('[part=chat-step]')).toBeNull();
    expect(text(answer!.querySelector('.work-line'))).toBe('Checked the order · 1 step ▸');
    expect(answer!.querySelector('[part=chat-text]')!.textContent).toBe('I asked for a refund of $86.40.\nPriya will look at it.');
    expect(text(answer!.querySelector('[part=chat-notice]'))).toBe('Refunds need one approval.');
    expect(($(el, 'textarea') as HTMLTextAreaElement).value).toBe('');
    // The second message goes to the same conversation, nothing started.
    await say(el, 'Thanks');
    await until(() => sent.length === 2);
    expect(starts).toBe(1);
  });

  it('a change the assistant asked for is the card, compact, with my rights and my click', async () => {
    const { el, server } = await chat();
    await until(() => $(el, 'textarea'));
    await say(el, 'Refund');
    const card = () => $(el, 'vetoable-change')!;
    await until(() => card() && $(card(), '[data-action=approve]'));
    expect(card().hasAttribute('compact')).toBe(true);
    expect(text($(card(), '[part=title]'))).toBe('Refund $49.90 · Order 10249');
    expect($(card(), '[part=actions] [part=more-toggle]')).not.toBeNull(); // More details in the one action row
    await userEvent.click($(card(), '[data-action=approve]')!);
    await until(() => text($(card(), '[part=status-sentence]')).startsWith('Approved'));
    expect(server.fetch.calls.filter((c) => c.method === 'POST' && c.url.pathname.endsWith('/approve'))).toHaveLength(1);
  });

  it('Shift+Enter is a new line, not a send; an empty message is not sent', async () => {
    const { el } = await chat();
    await until(() => $(el, 'textarea'));
    await userEvent.click($(el, 'textarea')!);
    await userEvent.keyboard('first{Shift>}{Enter}{/Shift}second');
    expect(sent).toHaveLength(0);
    expect(($(el, 'textarea') as HTMLTextAreaElement).value).toBe('first\nsecond');
    await userEvent.keyboard('{Enter}');
    await until(() => sent.length === 1);
    expect(sent[0]!.text).toBe('first\nsecond');
    await userEvent.keyboard('{Enter}');
    expect(sent).toHaveLength(1);
  });

  it('a script cannot send: requestSubmit and click are not a person (U10)', async () => {
    const { el } = await chat();
    await until(() => $(el, 'textarea'));
    ($(el, 'textarea') as HTMLTextAreaElement).value = 'sneaky';
    $(el, 'textarea')!.dispatchEvent(new InputEvent('input'));
    ($(el, 'form') as HTMLFormElement).requestSubmit(); // the browser marks this submit trusted: it must do nothing
    $(el, '[part~=send]')!.click();
    await until(() => $(el, '.failed'));
    expect(text($(el, '.failed'))).toContain('That needs a click on the button.');
    await new Promise((r) => setTimeout(r, 50));
    expect(sent).toHaveLength(0);
    expect(starts).toBe(0);
  });
});

describe('<vetoable-chat>: when it does not go through', () => {
  it.each([
    [409, 'conflict', 'The assistant is still answering the previous message. Try again in a moment.'],
    [429, 'rate-limited', 'Slow down a little: too many messages in a short time. Try again in a moment.'],
    [503, 'unavailable', 'The assistant is not available right now. Try again later.'],
  ] as const)('%i %s: "Not sent" and Send again re-sends the same message id', async (status, code, words) => {
    let fail = true;
    const { el } = await chat({ send: (b) => (fail ? problem(status, code) : json(turn(b.text, b.clientMessageId))) });
    await until(() => $(el, 'textarea'));
    await say(el, 'Refund');
    await until(() => $(el, '[data-state=failed]'));
    expect(text($(el, '[data-state=failed] .failed'))).toBe(`Not sent. ${words}`);
    fail = false;
    await userEvent.click($(el, '[data-state=failed] button')!);
    await until(() => $$(el, '[part~=message]').length === 2);
    expect(sent).toHaveLength(2);
    expect(sent[1]!.clientMessageId).toBe(sent[0]!.clientMessageId);
    expect($(el, '[data-state=failed]')).toBeNull();
  });

  it('after a failure, the same text sent again from the box keeps its message id (never run twice)', async () => {
    let fail = true;
    const { el } = await chat({ send: (b) => (fail ? problem(503, 'unavailable') : json(turn(b.text, b.clientMessageId))) });
    await until(() => $(el, 'textarea'));
    await say(el, 'Refund');
    await until(() => $(el, '[data-state=failed]'));
    fail = false;
    await userEvent.click($(el, '[part~=send]')!);
    await until(() => $$(el, '[part~=message]').length === 2);
    expect(sent[1]!.clientMessageId).toBe(sent[0]!.clientMessageId);
  });

  it('a customer is refused here; a conversation that is gone starts again with the same message', async () => {
    const { el } = await chat({ start: () => problem(403, 'forbidden') });
    await until(() => $(el, 'textarea'));
    await say(el, 'Hi');
    await until(() => $(el, '[data-state=failed]'));
    expect(text($(el, '[data-state=failed] .failed'))).toBe('Not sent. This chat is for staff.');
    document.body.replaceChildren();
    starts = 0;
    let gone = true;
    const { el: old } = await chat({ send: (b) => (gone ? problem(404, 'not-found') : json(turn(b.text, b.clientMessageId))) }, 'conversation-id="c_old"');
    await until(() => $(old, 'textarea'));
    await say(old, 'Hello again');
    await until(() => $(old, '[data-state=failed]'));
    expect(old.getAttribute('conversation-id')).toBeNull();
    gone = false;
    await userEvent.click($(old, '[data-state=failed] button')!);
    await until(() => old.getAttribute('conversation-id') === CONV);
    expect(starts).toBe(1);
  });

  it('too long a message is said before sending', async () => {
    const { el } = await chat();
    await until(() => $(el, 'textarea'));
    const box = $(el, 'textarea') as HTMLTextAreaElement;
    box.removeAttribute('maxlength');
    await userEvent.click(box);
    box.value = 'x'.repeat(4001);
    box.dispatchEvent(new InputEvent('input'));
    await userEvent.keyboard('{Enter}');
    await until(() => $(el, '.chat > .failed'));
    expect(text($(el, '.chat > .failed'))).toBe('That message is too long (at most 4000 characters).');
    expect(sent).toHaveLength(0);
  });
});

describe('<vetoable-chat>: history and the page', () => {
  it('a known conversation loads its history, page by page, oldest first; a gone one is forgotten', async () => {
    const { el } = await chat(
      {
        history: (c) =>
          json(c ? { items: [message('m2', 'assistant', [part('text', { text: 'second' })])], next: null } : { items: [message('m1', 'me', [part('text', { text: 'first' })])], next: 'p2' }),
      },
      `conversation-id="${CONV}"`,
    );
    await until(() => $$(el, '[part~=message]').length === 2);
    expect($$(el, '[part=chat-text]').map((p) => p.textContent)).toEqual(['first', 'second']);
    document.body.replaceChildren();
    sessionStorage.setItem('vetoable-chat:/vetoable', 'c_gone');
    const { el: gone } = await chat({ history: () => problem(404, 'not-found'), list: () => problem(404, 'not-found') }); // a server without the list
    await until(() => sessionStorage.getItem('vetoable-chat:/vetoable') === null); // the server's list first (none here), then this tab's: gone
    expect(gone.getAttribute('conversation-id')).toBeNull();
  });

  it('New conversation forgets the old one without writing anything', async () => {
    const { el } = await chat({}, `conversation-id="${CONV}"`);
    await until(() => $(el, 'textarea'));
    await userEvent.click($(el, '[part=new-conversation]')!); // a quiet action in the header
    expect(el.getAttribute('conversation-id')).toBeNull();
    expect(starts).toBe(0);
  });

  it('no links in the header: the console menu leads there (product map §3)', async () => {
    const { el } = await chat({ meta: () => json(meta({ features: { chat: true, agentRuns: true, agents: true } })) });
    await until(() => $(el, 'textarea'));
    await new Promise((r) => setTimeout(r, 50));
    expect($$(el, '[part=link]')).toHaveLength(0);
    expect(text($(el, '.head .title'))).toBe('Assistant');
    expect($(el, '.head [part=new-conversation]')!.getAttribute('aria-label')).toBe('New conversation');
  });

  it('the server says I am not staff: the chat says so and offers no send', async () => {
    const { el } = await chat({ meta: () => json(meta({ me: { id: 'nina', name: 'Nina', kind: 'person', staff: false } })) });
    await until(() => text($(el, '.chat > .failed')) === 'This is only available to staff.');
    expect(($(el, 'textarea') as HTMLTextAreaElement).disabled).toBe(true);
    expect(($(el, '[part~=send]') as HTMLButtonElement).disabled).toBe(true);
    expect(starts).toBe(0);
  });

  it('a part kind this window does not register is not drawn', async () => {
    const { el } = await chat({
      history: () => json({ items: [message('m1', 'assistant', [part('text', { text: 'hello' }), part('secret-kind', { text: 'never shown' })])], next: null }),
    }, `conversation-id="${CONV}"`);
    await until(() => $(el, '[part=chat-text]'));
    expect(deepText(el)).not.toContain('never shown');
  });

  it.each([
    ['light', 1280],
    ['dark', 360],
  ] as const)('axe, no "{{", nothing sideways (%s, %i px), with a card in the lane', async (theme, width) => {
    const { el } = await chat({}, `theme="${theme}"`, width);
    await until(() => $(el, 'textarea'));
    await say(el, 'Refund');
    await until(() => $(el, 'vetoable-change') && $($(el, 'vetoable-change')!, '[data-action]'));
    expect(await a11y(el)).toEqual([]);
    expect(deepText(el)).not.toContain('{{');
    const box = $(el, '.chat')!;
    expect(box.scrollWidth).toBeLessThanOrEqual(box.clientWidth + 1);
  });
});

describe('the chat core can be split from the staff windows (design §19)', () => {
  const SOURCES = import.meta.glob('../src/**/*.ts', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
  /** Every module a file reaches through relative value imports (type-only imports are erased). */
  function reach(file: string, seen = new Set<string>()): Set<string> {
    if (seen.has(file)) return seen;
    seen.add(file);
    const src = SOURCES[file] ?? '';
    for (const m of src.matchAll(/^import\s+(?!type\b)(?:[^'"]*from\s+)?['"](\.[^'"]+)['"]/gm)) {
      const target = new URL(m[1]!.replace(/\.js$/, '.ts'), `file:///x/${file.replace(/^\.\.\//, '')}`).pathname.replace(/^\/x\//, '../');
      reach(target, seen);
    }
    return seen;
  }
  const staffOnly = /\/(change|changes|runs|agents|audit|records)\//;

  it('the core and the safe parts reach no staff window; the staff parts do (the check sees it)', () => {
    expect(reach('../src/chat/core.ts').size).toBeGreaterThan(3); // the check follows imports (base, theme, client words)
    for (const f of ['../src/chat/core.ts', '../src/chat/parts-safe.ts'])
      expect([...reach(f)].filter((x) => staffOnly.test(x)), f).toEqual([]);
    expect([...reach('../src/chat/parts-staff.ts')].some((x) => /\/change\//.test(x))).toBe(true);
  });
});
