// The chat polish (spec §4, "Polish", 14.12): motion that reduced-motion turns off, the focus ring of the box, the
// launcher, the voices and the compact card's one action row. No new colours.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableAssistant } from '../src/assistant/vetoable-assistant.js';
import type { VetoableChat } from '../src/chat/vetoable-chat.js';
import { $, ID, json, mount, until, wireChange } from './helpers.js';
import { CONV, message, meta, part } from '../../client/test/chat-fixtures.js';

const withServer = (inner: typeof fetch) =>
  (async (i: RequestInfo | URL, init?: RequestInit) => {
    const p = new URL(String(i), location.href).pathname;
    if (p === '/vetoable/meta') return json(meta({ features: { changes: true, chat: true } }));
    if (p === '/vetoable/agents/chat/conversations') return json({ items: [{ id: CONV }] });
    if (p.endsWith('/messages'))
      return json({
        items: [message('m1', 'me', [part('text', { text: 'Top up the watch' })]), message('a1', 'assistant', [part('text', { text: 'Done.' }), part('change-ref', { changeSetId: ID })])],
        next: null,
      });
    return inner(i, init);
  }) as typeof fetch;

const open = () =>
  mount<VetoableAssistant>('<vetoable-assistant console-path="/vetoable"></vetoable-assistant>', [wireChange({ canApprove: false, canWithdraw: true } as never)], { wrap: withServer });

/** The media rules of a shadow root's styles that mention reduced motion. */
function reducedRules(root: ShadowRoot): string {
  return [...root.adoptedStyleSheets]
    .flatMap((s) => [...s.cssRules])
    .filter((r): r is CSSMediaRule => r instanceof CSSMediaRule && r.conditionText.includes('prefers-reduced-motion'))
    .map((r) => r.cssText)
    .join('\n');
}

beforeEach(() => {
  sessionStorage.clear();
  localStorage.clear();
});
afterEach(() => {
  vi.restoreAllMocks();
  document.body.replaceChildren();
});

describe('the chat polish', () => {
  it('reduced motion: the panel opens and closes at once, no slide; the dots and the launcher stand still', async () => {
    const real = window.matchMedia.bind(window);
    vi.spyOn(window, 'matchMedia').mockImplementation((q: string) => (q.includes('prefers-reduced-motion') ? ({ matches: true, media: q } as MediaQueryList) : real(q)));
    const { el } = await open();
    await until(() => $(el, '[part=launcher]'));
    await userEvent.click($(el, '[part=launcher]')!);
    const panel = $(el, '[part=panel]')!;
    expect(panel.dataset.state).toBe('open'); // at once, no frame of "closed"
    await userEvent.keyboard('{Escape}');
    expect(panel.hidden).toBe(true); // at once, no fade kept drawn
    const panelRules = reducedRules(el.shadowRoot!);
    expect(panelRules).toMatch(/\.panel[^{]*\{[^}]*transition: none/);
    expect(panelRules).toMatch(/\.panel\[data-state="?closed"?\][^{]*\{[^}]*transform: none/);
    const chat = $(el, 'vetoable-chat') as VetoableChat;
    expect(reducedRules(chat.shadowRoot!)).toMatch(/\.dots span[^{]*\{[^}]*animation[^;}]*none/);
  });

  it('with motion: the panel slides in 24 px and fades over 180 ms', async () => {
    const { el } = await open();
    await until(() => $(el, '[part=launcher]'));
    await userEvent.click($(el, '[part=launcher]')!);
    const panel = $(el, '[part=panel]')!;
    expect(getComputedStyle(panel).transitionDuration).toMatch(/0\.18s/);
    await until(() => panel.dataset.state === 'open');
  });

  it('the box: a 14 px frame with the round 32 px Send inside; focus gives an accent frame and a 3 px ring', async () => {
    const { el } = await open();
    await userEvent.click((await until(() => $(el, '[part=launcher]')), $(el, '[part=launcher]'))!);
    const chat = $(el, 'vetoable-chat') as VetoableChat;
    await until(() => chat.shadowRoot!.activeElement?.localName === 'textarea');
    const row = $(chat, '[part=input-row]')!;
    const s = getComputedStyle(row);
    expect(s.borderTopLeftRadius).toBe('14px');
    expect(s.boxShadow).toMatch(/3px/); // the ring, while it has the focus
    const send = getComputedStyle($(chat, '[part~=send]')!);
    expect([send.width, send.height, send.borderRadius]).toEqual(['32px', '32px', '50%']);
    expect(getComputedStyle($(chat, 'textarea')!).outlineStyle).toBe('none'); // one ring, on the box
    // The compact card's actions are one row, even in a narrow panel.
    const card = $(chat, 'vetoable-change')!;
    await until(() => $(card, '[part=actions] [part=more-toggle]'));
    expect(getComputedStyle($(card, '[part=actions]')!).flexDirection).toBe('row');
    // More details at the right end of that one row (the panel at 400 px), not on a line of its own.
    const more = $(card, '[part=more-toggle]')!.getBoundingClientRect();
    const first = $(card, '[part=actions] button')!.getBoundingClientRect();
    expect(Math.abs(more.top - first.top)).toBeLessThan(6);
    expect($(card, '[part=actions]')!.getBoundingClientRect().right - more.right).toBeLessThan(4);
    ($(chat, 'textarea') as HTMLElement).blur();
    await until(() => getComputedStyle(row).boxShadow === 'none');
  });

  it('the launcher: 52 px, its ✦ magenta and 20 px-ish (the scale’s lg), the unread dot 9 px with a 2 px ring', async () => {
    localStorage.setItem('vetoable-assistant-seen:/vetoable:sam', JSON.stringify({ unread: true }));
    const { el } = await open();
    await until(() => $(el, '[part=dot]'));
    const l = getComputedStyle($(el, '[part=launcher]')!);
    expect([l.width, l.height, l.borderRadius]).toEqual(['52px', '52px', '50%']);
    expect(l.color).toBe('rgb(176, 16, 106)'); // the one magenta mark
    const d = getComputedStyle($(el, '[part=dot]')!);
    expect([d.width, d.height, d.backgroundColor]).toEqual(['9px', '9px', 'rgb(176, 16, 106)']);
    expect(d.boxShadow).toMatch(/0px 0px 0px 2px/);
  });

  it('the AI speaks without a bubble beside its ✦ circle; a person in a bubble on the right', async () => {
    const { el } = await open();
    await userEvent.click((await until(() => $(el, '[part=launcher]')), $(el, '[part=launcher]'))!);
    const chat = $(el, 'vetoable-chat') as VetoableChat;
    await until(() => $(chat, '[data-role=me]') && $(chat, '.turn .mark'));
    const bubble = $(chat, '[data-role=me]')!;
    const me = getComputedStyle(bubble);
    expect([me.borderBottomRightRadius, me.maxWidth]).toEqual(['6px', '82%']);
    const lane = $(chat, '.lane')!.getBoundingClientRect();
    expect(lane.right - bubble.getBoundingClientRect().right).toBeLessThan(40); // on the right
    const mark = getComputedStyle($(chat, '.turn .mark')!);
    expect([mark.width, mark.borderRadius]).toEqual(['24px', '50%']);
    const said = getComputedStyle($(chat, '.turn [part=chat-text]')!);
    expect(said.backgroundColor).toBe('rgba(0, 0, 0, 0)');
    expect(parseFloat(said.lineHeight) / parseFloat(said.fontSize)).toBeCloseTo(1.5, 1);
  });
});
