// <vetoable-assistant> (ADR 0016 §22, spec §4 "the assistant in the app"): a ✦ launcher and a panel over the page around
// the same chat; staff only; Escape, the focus inside and back; the current conversation is the person's newest; a dot
// for news while closed; cards link to the Inbox; a phone gets the whole screen; the host decides the layer.
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { page, userEvent } from 'vitest/browser';
import type { VetoableAssistant } from '../src/assistant/vetoable-assistant.js';
import type { VetoableChat } from '../src/chat/vetoable-chat.js';
import { $, $$, ID, a11y, json, mount, problem, text, until, wireChange } from './helpers.js';
import { CONV, message, meta, part } from '../../client/test/chat-fixtures.js';

type State = { meta?: unknown; list?: () => Response; history?: () => Response };

function server(state: State) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/meta') return json(state.meta ?? meta({ features: { changes: true, chat: true } }));
      if (u.pathname === '/vetoable/agents/chat/conversations') return (state.list ?? (() => problem(404, 'not-found')))();
      if (u.pathname.endsWith('/messages') && (init?.method ?? 'GET') === 'GET') return (state.history ?? (() => json({ items: [], next: null })))();
      return inner(i, init);
    }) as typeof fetch;
}

const answer = (n: number) => ({
  items: [
    message('m1', 'me', [part('text', { text: 'Refund the vase' })]),
    ...Array.from({ length: n }, (_, k) => message(`a${k}`, 'assistant', [part('text', { text: `answer ${k}` }), ...(k === 0 ? [part('change-ref', { changeSetId: ID })] : [])])),
  ],
  next: null,
});

const mountIt = (state: State = {}, attrs = '', changes = [wireChange()], width?: number) =>
  mount<VetoableAssistant>(`<vetoable-assistant console-path="/vetoable" ${attrs}></vetoable-assistant>`, changes, { wrap: server(state), width });

const launcher = (el: Element) => $(el, '[part=launcher]') as HTMLButtonElement | null;
const panel = (el: Element) => $(el, '[part=panel]')!;
const chatOf = (el: Element) => $(el, 'vetoable-chat') as VetoableChat;

beforeEach(() => {
  sessionStorage.clear();
  localStorage.clear();
});
afterEach(() => {
  document.body.replaceChildren();
  sessionStorage.clear();
  localStorage.clear();
});

describe('<vetoable-assistant>', () => {
  it('staff only: nothing at all for someone not staff, signed out, or without the chat mapped', async () => {
    for (const m of [
      meta({ me: { id: 'ann', name: 'Ann', kind: 'person', staff: false }, features: { chat: true } }),
      meta({ me: null, features: { chat: true } }),
      meta({ features: { chat: false } }),
    ]) {
      const { el } = await mountIt({ meta: m });
      await new Promise((r) => setTimeout(r, 80));
      expect(el.shadowRoot!.querySelectorAll('*')).toHaveLength(0);
      document.body.replaceChildren();
    }
    const { el } = await mountIt();
    await until(() => launcher(el));
    expect(launcher(el)!.getAttribute('aria-label')).toBe('Assistant');
    expect(text(launcher(el))).toBe('✦');
  });

  it('opens over the page (not modal), the focus in the box; Tab stays inside; Escape closes and gives the focus back', async () => {
    const { el } = await mountIt();
    await until(() => launcher(el));
    expect(panel(el).hidden).toBe(true);
    await userEvent.click(launcher(el)!);
    expect(launcher(el)!.getAttribute('aria-expanded')).toBe('true');
    expect(panel(el).getAttribute('role')).toBe('dialog');
    expect(panel(el).hasAttribute('aria-modal')).toBe(false);
    await until(() => chatOf(el).shadowRoot!.activeElement?.localName === 'textarea');
    expect(text($(el, '[part=to-console]'))).toBe('Open in console ↗');
    expect(getComputedStyle($(chatOf(el), '[part=chat-head]')!).display).toBe('none'); // "Assistant" once, in the panel's header
    expect($(el, '[part=to-console]')!.getAttribute('href')).toBe('/vetoable#/assistant');
    // Tab past the end comes back to the top; Shift+Tab past the top goes to the end.
    ($$(el, '.trap')[1] as HTMLElement).focus();
    expect(el.shadowRoot!.activeElement).toBe($(el, '[part=to-console]'));
    ($$(el, '.trap')[0] as HTMLElement).focus();
    await until(() => chatOf(el).shadowRoot!.activeElement?.localName === 'button');
    await userEvent.keyboard('{Escape}');
    await until(() => panel(el).hidden);
    expect(el.shadowRoot!.activeElement).toBe(launcher(el));
    expect(launcher(el)!.getAttribute('aria-expanded')).toBe('false');
  });

  it("the current conversation is the newest on the server; without that list, this tab's", async () => {
    const { el } = await mountIt({ list: () => json({ items: [{ id: CONV, createdAtUtc: '2026-12-14T09:00:00Z' }] }), history: () => json(answer(1)) });
    await until(() => chatOf(el)?.conversationId === CONV);
    document.body.replaceChildren();
    sessionStorage.setItem('vetoable-chat:/vetoable', 'c_tab');
    const { el: tab } = await mountIt({ history: () => json(answer(1)) });
    await until(() => chatOf(tab)?.conversationId === 'c_tab');
  });

  it('a dot when an answer came while closed (remembered in this browser); opening reads it', async () => {
    let n = 1;
    const { el } = await mountIt({ list: () => json({ items: [{ id: CONV }] }), history: () => json(answer(n)) });
    await until(() => chatOf(el)?.conversationId === CONV && $$(chatOf(el), '[part~=message]').length > 0);
    expect($(el, '[part=dot]')).toBeNull(); // the first sight is not news
    n = 2;
    await chatOf(el).loadHistory(CONV); // a new answer arrived (as after a send, or on another page)
    await until(() => $(el, '[part=dot]'));
    expect(launcher(el)!.getAttribute('aria-label')).toBe('Assistant, something new');
    document.body.replaceChildren();
    const { el: again } = await mountIt({ list: () => json({ items: [{ id: CONV }] }), history: () => json(answer(2)) });
    await until(() => $(again, '[part=dot]')); // remembered after a reload
    await userEvent.click(launcher(again)!);
    await until(() => !$(again, '[part=dot]'));
    expect(JSON.parse(localStorage.getItem('vetoable-assistant-seen:/vetoable:sam')!).unread).toBe(false);
  });

  it("a dot when a suggestion of this thread is decided while closed", async () => {
    const { el, server: s, client } = await mountIt({ list: () => json({ items: [{ id: CONV }] }), history: () => json(answer(1)) });
    await until(() => chatOf(el)?.conversationId === CONV && $(chatOf(el), 'vetoable-change'));
    await new Promise((r) => setTimeout(r, 100));
    expect($(el, '[part=dot]')).toBeNull();
    s.set(wireChange({ status: 'Rejected', version: 2, canApprove: false }));
    await client.refreshAll(); // what the event stream does when it is decided
    await until(() => $(el, '[part=dot]'));
  });

  it('cards: compact, "Open in Inbox ↗" to the console; decision buttons only for someone who may approve', async () => {
    const { el } = await mountIt({ list: () => json({ items: [{ id: CONV }] }), history: () => json(answer(1)) }, '', [wireChange({ canApprove: false, canWithdraw: true })]);
    await userEvent.click((await until(() => launcher(el)), launcher(el))!);
    const card = () => $(chatOf(el), 'vetoable-change');
    await until(() => card() && $(card()!, '[part=title]'));
    expect(card()!.hasAttribute('compact')).toBe(true);
    const link = $(chatOf(el), '[part=open-in-inbox]')!;
    expect(text(link)).toBe('Open in Inbox ↗');
    expect(link.getAttribute('href')).toBe(`/vetoable#/inbox/${ID}`);
    expect($(card()!, '[data-action=approve]')).toBeNull();
  });

  it('a phone: the panel is the whole screen, with a Close that says it', async () => {
    await page.viewport(390, 844);
    const { el } = await mountIt({}, 'style="--vt-assistant-width: 300px"', [wireChange()], 390);
    await until(() => launcher(el));
    await userEvent.click(launcher(el)!);
    await until(() => panel(el).dataset.state === 'open');
    await new Promise((r) => setTimeout(r, 250)); // its 180 ms opening
    const r = panel(el).getBoundingClientRect();
    expect([Math.round(r.left), Math.round(r.width)]).toEqual([0, innerWidth]); // the host's width is for a laptop
    expect(text($(el, '[part=close]'))).toBe('✕ Close');
    await page.viewport(1280, 860);
  });

  it('the host decides the layer: under its modal by default, over it with --vt-layer', async () => {
    const modal = document.createElement('div');
    modal.style.cssText = 'position:fixed;inset:0;z-index:1500;background:rgba(0,0,0,.2)';
    const { el } = await mountIt();
    await until(() => launcher(el));
    document.body.append(modal);
    const at = () => {
      const r = launcher(el)!.getBoundingClientRect();
      return document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    };
    expect(at()).toBe(modal); // 1000 < 1500: the host's modal wins
    el.style.setProperty('--vt-layer', '2000');
    expect(at()).toBe(el); // the launcher (in its shadow) is on top
    expect(getComputedStyle(launcher(el)!).zIndex).toBe('2000');
    modal.remove();
  });

  it('axe AA, open, in light and dark', async () => {
    for (const theme of ['light', 'dark']) {
      const { el } = await mountIt({ list: () => json({ items: [{ id: CONV }] }), history: () => json(answer(1)) }, `theme="${theme}"`);
      await until(() => launcher(el));
      await userEvent.click(launcher(el)!);
      await until(() => $(chatOf(el), 'vetoable-change') && $($(chatOf(el), 'vetoable-change')!, '[part=title]'));
      await until(() => panel(el).getAnimations().length === 0); // the 180 ms slide-in done: contrast at full opacity
      expect(await a11y(el), theme).toEqual([]);
      document.body.replaceChildren();
    }
  });
});
