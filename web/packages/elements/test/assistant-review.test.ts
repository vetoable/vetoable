// Review of s6/assistant (architect, 15.12): the conversation list falls back to this tab's thread on 404 only; Send is an ↑
// inside the input row; New conversation is a quiet header action; the placeholder is short and the Enter hint shows on
// keyboard focus only; the compact card's Withdraw is a quiet link and its date never sits alone on a line.
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { page, userEvent } from 'vitest/browser';
import type { VetoableAssistant } from '../src/assistant/vetoable-assistant.js';
import type { VetoableChat } from '../src/chat/vetoable-chat.js';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, ID, json, mount, problem, text, until, wireChange } from './helpers.js';
import { CONV, meta } from '../../client/test/chat-fixtures.js';

const withList = (list: () => Response) => (inner: typeof fetch) =>
  (async (i: RequestInfo | URL, init?: RequestInit) => {
    const p = new URL(String(i), location.href).pathname;
    if (p === '/vetoable/meta') return json(meta({ features: { changes: true, chat: true } }));
    if (p === '/vetoable/agents/chat/conversations') return list();
    if (p.endsWith('/messages')) return json({ items: [], next: null });
    return inner(i, init);
  }) as typeof fetch;

beforeEach(() => {
  sessionStorage.clear();
  localStorage.clear();
});
afterEach(() => {
  document.body.replaceChildren();
  sessionStorage.clear();
});

describe('the conversation list', () => {
  it.each([
    [401, 'unauthenticated'],
    [500, 'server'],
  ])('%i: the error is said, and no old thread is shown instead', async (status, code) => {
    sessionStorage.setItem('vetoable-chat:/vetoable', 'c_old');
    const { el } = await mount<VetoableChat>('<vetoable-chat></vetoable-chat>', [], { wrap: withList(() => problem(status, code)) });
    await until(() => $(el, '[role=alert]'));
    expect(text($(el, '[role=alert]'))).not.toBe('');
    expect(el.conversationId).toBeNull();
  });

  it('404 (a server without the list): this tab’s thread', async () => {
    sessionStorage.setItem('vetoable-chat:/vetoable', CONV);
    const { el } = await mount<VetoableChat>('<vetoable-chat></vetoable-chat>', [], { wrap: withList(() => problem(404, 'not-found')) });
    await until(() => el.conversationId === CONV);
    expect($(el, '[role=alert]')).toBeNull();
  });
});

describe('this tab\u2019s thread', () => {
  it('is what the tab held when the chat started: one written meanwhile (another window of this origin) is not taken', async () => {
    const { el } = await mount<VetoableChat>('<vetoable-chat></vetoable-chat>', [], {
      wrap: withList(() => problem(404, 'not-found')), // a server without the list: this tab's thread
    });
    // Another window writes its thread while this chat still waits for the list.
    sessionStorage.setItem('vetoable-chat:/vetoable', 'c_other_window');
    await new Promise((r) => setTimeout(r, 200));
    expect(el.conversationId).toBeNull();
  });
});

describe('the composer', () => {
  it('Send is an ↑ inside the input row; the placeholder is short; the Enter hint only on keyboard focus', async () => {
    const { el } = await mount<VetoableChat>('<vetoable-chat></vetoable-chat>', [], { wrap: withList(() => json({ items: [] })) });
    await until(() => $(el, 'textarea'));
    const send = $(el, '[part~=send]')!;
    expect(send.closest('[part=input-row]')).toBe($(el, '[part=input-row]'));
    expect([text(send), send.getAttribute('aria-label')]).toEqual(['↑', 'Send']);
    const box = $(el, 'textarea') as HTMLTextAreaElement;
    expect(box.placeholder).toBe('Ask the assistant…');
    const hint = () => getComputedStyle($(el, '[part=hint]')!).display;
    expect(hint()).toBe('none'); // not while the box is not in focus
    await userEvent.click(box);
    await until(() => hint() === 'block'); // only while the composer has the focus (polish 9)
    box.blur();
    await until(() => hint() === 'none');
    await userEvent.click(box);
    await until(() => hint() === 'block');
    expect(text($(el, '[part=hint]'))).toBe('Enter sends · Shift+Enter starts a new line');
  });
});

describe('New conversation, a quiet header action', () => {
  it('in the assistant’s header next to Open in console; an icon with its name on a phone', async () => {
    const { el } = await mount<VetoableAssistant>('<vetoable-assistant console-path="/vetoable"></vetoable-assistant>', [], {
      wrap: withList(() => json({ items: [{ id: CONV }] })),
    });
    await until(() => $(el, '[part=launcher]'));
    await userEvent.click($(el, '[part=launcher]')!);
    const chat = $(el, 'vetoable-chat') as VetoableChat;
    await until(() => chat.conversationId === CONV);
    const action = $(el, '.top [part=new-conversation]')!;
    expect(action.nextElementSibling).toBe($(el, '[part=to-console]'));
    expect([text(action), action.getAttribute('aria-label'), action.getAttribute('title')]).toEqual(['＋ New', 'New conversation', 'New conversation']);
    const top = $(el, '.top')!;
    expect(top.scrollWidth).toBeLessThanOrEqual(top.clientWidth); // ✕ in view
    await userEvent.click(action);
    expect(chat.conversationId).toBeNull();
    await page.viewport(390, 844);
    expect(top.scrollWidth).toBeLessThanOrEqual(top.clientWidth); // all of it on a phone too
    await page.viewport(1280, 860);
  });
});

describe('the compact card', () => {
  it('Withdraw is a quiet link-button, not the whole width; the date stays with the word before it', async () => {
    const box = document.createElement('div');
    box.style.width = '300px';
    const { el } = await mount<VetoableChange>(
      `<vetoable-change compact change-id="${ID}"></vetoable-change>`,
      [wireChange({ canApprove: false, canWithdraw: true, authorName: 'Priya', authorAgent: 'Catalog assistant' } as never)],
      { width: 300 },
    );
    void box;
    await until(() => $(el, '[part=actions] button'));
    const withdraw = [...el.shadowRoot!.querySelectorAll<HTMLButtonElement>('[part=actions] button')].find((b) => text(b).startsWith('Withdraw'))!;
    expect(withdraw.classList.contains('quiet')).toBe(true);
    expect(withdraw.getBoundingClientRect().width).toBeLessThan($(el, '[part=actions]')!.getBoundingClientRect().width * 0.6);
    // "· 4d" on the line of the word before it, never alone.
    const when = $(el, '.meta .when')!;
    const via = [...el.shadowRoot!.querySelectorAll('.meta b')].pop()!;
    const lastLine = [...via.getClientRects()].pop()!;
    expect(Math.abs(when.getBoundingClientRect().top - lastLine.top)).toBeLessThan(4);
  });
});
