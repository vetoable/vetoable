import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import { normalizeChange } from '@vetoable/client';
import type { VetoableChat } from '../src/chat/vetoable-chat.js';
import { splitIds, workLine, workingLine } from '../src/chat/turn-staff.js';
import { statusSentence } from '../src/change/sentence.js';
import { msg } from '../src/messages.js';
import { $, $$, ID, json, mount, text, until, wireChange } from './helpers.js';
import { CONV, conversation, message, meta, part } from '../../client/test/chat-fixtures.js';

// Spec §4 "Staff chat" (14.12): one assistant turn is one block - the answer, this turn's proposals, a refusal, the work -
// in that order whatever order its parts came in; a live line in the answer's place while it works.
const t = (key: string, params?: Record<string, string | number>) => msg('en', key as never, params);
const OTHER = '99999999-9999-4999-8999-999999999999';

const answerParts = () => [
  part('step', { name: 'describe_model' }),
  part('step', { name: 'query', summary: 'CatalogItem' }),
  part('refused', { name: 'query', text: "Unknown entity 'Product'." }),
  part('text', { text: `I proposed ${ID} for the watch; ${OTHER} is something else.` }),
  part('change-ref', { changeSetId: ID }),
];

/** The same turn, its parts spread over messages and in a given order. */
function turnOf(order: number[], split: boolean) {
  const parts = order.map((i) => answerParts()[i]!);
  const ai = split ? parts.map((p, i) => message(`a${i}`, 'assistant', [p])) : [message('a0', 'assistant', parts)];
  return { messages: [message('m1', 'me', [part('text', { text: 'Raise the watch price' })], { clientMessageId: 'c1' }), ...ai] };
}

let release: (() => void) | null = null;

function server(reply: () => unknown, hold = false) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/meta') return json(meta());
      if (u.pathname === '/vetoable/agents/chat/conversations' && init?.method === 'POST') return json(conversation(), { status: 201 });
      if (u.pathname.endsWith('/messages') && init?.method === 'POST') {
        if (hold) await new Promise<void>((r) => (release = r));
        return json(reply());
      }
      if (u.pathname.endsWith('/messages')) return json({ items: [], next: null });
      return inner(i, init);
    }) as typeof fetch;
}

const chat = (reply: () => unknown, opts: { hold?: boolean; width?: number; change?: Parameters<typeof wireChange>[0]; theme?: string } = {}) =>
  mount<VetoableChat>(`<vetoable-chat ${opts.theme ? `theme="${opts.theme}"` : ''}></vetoable-chat>`, [wireChange(opts.change ?? {})], {
    wrap: server(reply, opts.hold),
    width: opts.width,
  });

async function say(el: VetoableChat, words: string) {
  await userEvent.click($(el, 'textarea')!);
  await userEvent.keyboard(words);
  await userEvent.keyboard('{Enter}');
}

/** The block's slots in the order the page shows them. */
const slots = (block: Element) =>
  [...block.querySelectorAll('.answer, .cards, .refused, .work')].map((e) => e.className.split(' ')[0]);

beforeEach(() => sessionStorage.clear());
afterEach(() => {
  document.body.replaceChildren();
  release = null;
});

describe('<vetoable-chat>: one turn, one block', () => {
  const orders = [
    [0, 1, 2, 3, 4],
    [4, 3, 2, 1, 0],
    [2, 4, 0, 3, 1],
    [1, 4, 3, 0, 2],
  ];
  for (const order of orders)
    for (const split of [false, true])
      it(`answer → card → refusal → work, whatever the arrival order (${order.join('')}, ${split ? 'one message per part' : 'one message'})`, async () => {
        const { el } = await chat(() => turnOf(order, split));
        await say(el, 'Raise the watch price');
        await until(() => $(el, '[data-state=done]'));
        const blocks = $$(el, '.turn');
        expect(blocks).toHaveLength(1); // one block, however many messages carried it
        expect(slots(blocks[0]!)).toEqual(['answer', 'cards', 'refused', 'work']);
        expect($$(el, '.turn .mark')).toHaveLength(1); // ✦ once
      });

  it('while it works, one live line stands where the answer will be, announced once; the answer replaces it in place', async () => {
    const { el } = await chat(() => turnOf([0, 1, 2, 3, 4], false), { hold: true });
    await say(el, 'Raise the watch price');
    await until(() => $(el, '[part=chat-working]'));
    const working = $(el, '[part=chat-working]')!;
    expect(working.getAttribute('aria-live')).toBe('polite');
    expect(working.closest('.turn')!.getAttribute('aria-live')).toBe('off'); // the log does not announce it a second time
    expect($$(el, '[aria-live=polite]').filter((n) => n.closest('.turn'))).toHaveLength(1);
    expect(working.dataset.text).toBe('Working…'); // the words; the three dots beside them only move
    expect(working.querySelectorAll('.dots span')).toHaveLength(3);
    expect($(el, '.thinking')).toBeNull(); // no second "working" line
    const before = working.dataset.text;
    el.requestUpdate();
    await el.updateComplete;
    expect($(el, '[part=chat-working]')!.dataset.text).toBe(before); // its words never change while it works: said once
    const lane = $(el, '.lane')!;
    const at = [...lane.children].indexOf(working.closest('.turn')!);
    release!();
    await until(() => $(el, '[data-state=done]'));
    expect($(el, '[part=chat-working]')).toBeNull();
    expect([...lane.children].indexOf($(el, '.turn')!)).toBe(at); // the answer is where the live line was
    expect($(el, '.turn .answer [part=chat-text]')).not.toBeNull();
  });

  it('the work is one quiet line; its chips only when opened; a refusal is seen without opening', async () => {
    const { el } = await chat(() => turnOf([0, 1, 2, 3, 4], false));
    await say(el, 'Raise the watch price');
    await until(() => $(el, '[data-state=done]'));
    const line = $(el, '.work-line')!;
    expect(text(line)).toBe('Checked the catalog item · 2 steps ▸');
    expect(line.getAttribute('aria-expanded')).toBe('false');
    expect($$(el, '[part=chat-step]')).toHaveLength(0);
    expect(text($(el, '[part=chat-refused]'))).toBe("✕ Refused: Unknown entity 'Product'.");
    await userEvent.click(line);
    await until(() => $$(el, '[part=chat-step]').length === 2);
    expect($(el, '.work-line')!.getAttribute('aria-expanded')).toBe('true');
    expect($$(el, '[part=chat-step]').map((s) => text(s))).toEqual(['describe_model', 'query CatalogItem']);
  });

  it("this turn's proposal id in the AI's words is a link chip titled with the card; another id stays text", async () => {
    const { el } = await chat(() => turnOf([0, 1, 2, 3, 4], false));
    await say(el, 'Raise the watch price');
    await until(() => text($(el, '[part=change-link]')).includes('Refund'));
    const said = $(el, '.turn [part=chat-text]')!;
    expect(text($(el, '[part=change-link]'))).toBe('↗ Refund $49.90 · Order 10249');
    expect(said.textContent).not.toContain(ID);
    expect(said.textContent).toContain(OTHER);
    const opened = vi.fn();
    el.addEventListener('vetoable-open', (e) => {
      opened((e as CustomEvent).detail);
      e.preventDefault();
    });
    await userEvent.click($(el, '[part=change-link]')!);
    expect(opened).toHaveBeenCalledWith({ changeId: ID });
  });

  it('the card says where it stands in a sentence, instead of the pill (author: someone else approves)', async () => {
    const { el } = await chat(() => turnOf([3, 4], false), { change: { canApprove: false, canWithdraw: true } });
    await say(el, 'Raise the watch price');
    const card = () => $(el, 'vetoable-change')!;
    await until(() => card() && $(card(), '[part=status-sentence]'));
    expect(text($(card(), '[part=status-sentence]'))).toBe('Waiting for approval — 1 more person needs to approve. You asked for it, so someone else approves.');
    expect($(card(), '[part=status]')).toBeNull();
  });

  it('on a phone: the same order, nothing wider than the window, the card buttons full width', async () => {
    const { el } = await chat(() => turnOf([4, 2, 3, 0, 1], true), { width: 360 });
    await say(el, 'Raise the watch price');
    await until(() => $(el, '[data-state=done]'));
    expect(slots($(el, '.turn')!)).toEqual(['answer', 'cards', 'refused', 'work']);
    const lane = $(el, '.lane')!;
    expect(lane.scrollWidth).toBeLessThanOrEqual(lane.clientWidth);
    const card = $(el, 'vetoable-change')!;
    await until(() => $(card, '[data-action=approve]'));
    const button = $(card, '[data-action=approve]')!;
    const actions = $(card, '[part=actions]')!;
    const cs = getComputedStyle(actions);
    const inner = actions.clientWidth - parseFloat(cs.paddingLeft) - parseFloat(cs.paddingRight);
    expect(button.getBoundingClientRect().width).toBeGreaterThanOrEqual(inner - 1); // the whole width of the row
  });

  it('light and dark: the refusal is red and readable, the out-of-date sentence amber', async () => {
    for (const theme of ['light', 'dark']) {
      const { el } = await chat(() => turnOf([0, 1, 2, 3, 4], false), { theme, change: { status: 'Stale' } });
      await say(el, 'Raise the watch price');
      await until(() => $(el, '[part=chat-refused]') && $(el, 'vetoable-change') && $($(el, 'vetoable-change')!, '[part=status-sentence]'));
      const red = getComputedStyle($(el, '[part=chat-refused]')!);
      const amber = $($(el, 'vetoable-change')!, '[part=status-sentence]')!;
      expect(amber.dataset.tone).toBe('warn');
      const warn = getComputedStyle(amber).color;
      expect(warn).not.toBe(getComputedStyle($(el, '.lane')!).color); // amber, not the ink
      expect(red.color).not.toBe(getComputedStyle($(el, '.lane')!).color); // red, not the ink
      expect(text(amber)).toBe('Out of date — ask again');
      expect(contrast(red.color, getComputedStyle($(el, '.lane')!).backgroundColor === 'rgba(0, 0, 0, 0)' ? (theme === 'dark' ? 'rgb(0, 0, 0)' : 'rgb(255, 255, 255)') : getComputedStyle($(el, '.lane')!).backgroundColor)).toBeGreaterThanOrEqual(4.5);
      document.body.replaceChildren();
      sessionStorage.clear();
    }
  });
});

describe('the compact card meta (the "assistanton" bug)', () => {
  it('names and the date are separate words', async () => {
    const { el } = await chat(() => turnOf([3, 4], false));
    await say(el, 'Raise the watch price');
    const card = () => $(el, 'vetoable-change')!;
    await until(() => card() && $(card(), '.meta'));
    const meta = ($(card(), '.meta') as HTMLElement).innerText.replace(/\s+/g, ' '); // as rendered and read aloud
    expect(meta).toMatch(/Northwind Assistant · \S+ on /); // the date kept with the name, then the hidden "on 9 Dec"
    expect(meta).not.toMatch(/Assistanton|[a-z]on [A-Z][a-z]{2} \d/);
    // The separator cannot collapse, whatever the host's white-space: the hidden date starts with a non-breaking space.
    expect($(card(), '.meta .vh')!.textContent!.startsWith('\u00a0on ')).toBe(true);
  });
});

describe('the words of a turn (no rendering)', () => {
  it('the live line says what the last tool is doing', () => {
    expect(workingLine(t, [])).toBe('Working…');
    expect(workingLine(t, [part('step', { name: 'describe_model' }) as never])).toBe('Working… looking at what’s there');
    expect(workingLine(t, [part('step', { name: 'query', summary: 'CatalogItem' }) as never])).toBe('Working… checking the catalog item');
    expect(workingLine(t, [part('step', { name: 'get' }) as never])).toBe('Working… looking things up');
    expect(workingLine(t, [part('step', { name: 'prices_change' }) as never])).toBe('Working… preparing a suggestion');
  });

  it('the work line: what it last looked at, and the steps', () => {
    expect(workLine(t, [part('step', { name: 'query', summary: 'Order' }), part('step', { name: 'refunds_issue' })] as never)).toBe('Checked the order · 2 steps');
    expect(workLine(t, [part('step', { name: 'refunds_issue' })] as never)).toBe('Made a suggestion · 1 step');
    expect(workLine(t, [part('step', { name: 'describe_model' })] as never)).toBe('Looked at what’s there · 1 step');
  });

  it('ids: only the ones given are split out, in any case', () => {
    expect(splitIds(`a ${ID.toUpperCase()} b ${OTHER}`, [ID])).toEqual(['a ', { id: ID }, ` b ${OTHER}`]);
    expect(splitIds('no ids', [ID])).toEqual(['no ids']);
  });

  it('the status sentence from the fields the card has', () => {
    const s = (over: Parameters<typeof wireChange>[0]) => statusSentence(t as never, normalizeChange(wireChange(over)));
    expect(s({ canApprove: true }).text).toBe('Waiting for your approval');
    expect(s({ canApprove: false, canWithdraw: true, requiredApprovals: 3, approvals: 1 }).text).toMatch(/^Waiting for approval — 2 more people need to approve\. You asked/);
    const nora = { approverId: 'nora', approverName: 'Nora', decision: 'Approve', atUtc: '2026-12-14T10:00:00Z', reason: null };
    expect(s({ status: 'Applied', decisions: [nora] } as never).text).toBe('Approved by Nora — applied');
    expect(s({ status: 'Approved', decisions: [nora] } as never).text).toBe('Approved by Nora — it is applied next');
    const marcus = { approverId: 'marcus', approverName: 'Marcus', decision: 'Reject', atUtc: '2026-12-14T10:00:00Z', reason: 'Too much' };
    expect(s({ status: 'Rejected', decisions: [marcus] } as never)).toEqual({ text: 'Rejected by Marcus: “Too much”', tone: 'no' });
    expect(s({ status: 'Stale' })).toEqual({ text: 'Out of date — ask again', tone: 'warn' });
  });
});

function contrast(a: string, b: string): number {
  const lum = (c: string) => {
    const [r, g, bl] = c.match(/[\d.]+/g)!.slice(0, 3).map(Number).map((v) => {
      const x = v / 255;
      return x <= 0.03928 ? x / 12.92 : ((x + 0.055) / 1.055) ** 2.4;
    }) as [number, number, number];
    return 0.2126 * r + 0.7152 * g + 0.0722 * bl;
  };
  const [hi, lo] = [lum(a), lum(b)].sort((x, y) => y - x) as [number, number];
  return (hi + 0.05) / (lo + 0.05);
}

void CONV;
