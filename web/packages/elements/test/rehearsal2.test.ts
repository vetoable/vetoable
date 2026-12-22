// What the second eShop rehearsal showed a viewer, each fixed and held here (in real Chromium, trusted input):
//  2. fact chips by record, at most three, "+N more" as text;
//  3. an event-log row on a person's card is its "Will notify" line only (raw rows under More details);
//  4. date and time values in the viewer's zone, in the decisions' format;
//  5. the popup's scrolling: a new answer's start at the top, More details brought into view, the card dialog locks the page;
//  6. the first click opens at once, on a busy page too; typing never scrolls the page;
//  7. the panel leaves the host's header (64 px by default, --vt-assistant-top).
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { page, userEvent } from 'vitest/browser';
import type { QuestionFact } from '@vetoable/client';
import type { VetoableAssistant } from '../src/assistant/vetoable-assistant.js';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import type { VetoableChat } from '../src/chat/vetoable-chat.js';
import type { VetoableConsole } from '../src/console/vetoable-console.js';
import { factChips } from '../src/change/questions.js';
import { formatWhen } from '../src/change/parts.js';
import { $, $$, ID, json, mount, text, until, wireChange } from './helpers.js';
import { CONV, message, meta, part } from '../../client/test/chat-fixtures.js';
import { questionPage, turn as questionTurn } from '../../client/test/questions-fixtures.js';

beforeEach(() => {
  sessionStorage.clear();
  localStorage.clear();
});
afterEach(() => {
  document.body.replaceChildren();
  document.documentElement.removeAttribute('style');
  history.replaceState(null, '', location.pathname + location.search);
  vi.restoreAllMocks();
});

const fact = (entity: string, key: string, field: string, value: string): QuestionFact => ({ tool: 'get', entity, key, field, value, entityLabel: null, fieldLabel: null, recordName: null });

describe('2. fact chips, one per record', () => {
  it('groups by record with up to three fields; at most three chips; the rest is "+N more"; a field that repeats the key is left out', () => {
    const { chips, more } = factChips([
      fact('CatalogItem', '99', 'Id', '99'),
      fact('CatalogItem', '99', 'Price', '199.99'),
      fact('CatalogItem', '99', 'AvailableStock', '100'),
      fact('CatalogItem', '99', 'MaxStockThreshold', '200'),
      fact('CatalogItem', '99', 'RestockThreshold', '10'),
      fact('Order', '1', 'Paid', '100'),
      fact('Order', '2', 'Paid', '50'),
      fact('Order', '3', 'Paid', '20'),
    ]);
    expect(chips).toEqual(['Catalog Item #99 · Price 199.99 · Available stock 100 · Max stock threshold 200', 'Order #1 · Paid 100', 'Order #2 · Paid 50']);
    expect(more).toBe(2); // RestockThreshold of #99, and Order #3
  });

  it('rehearsal 3: in the card\'s words - the record by its name and key, labels for fields, the name not repeated as a field', () => {
    const named = (field: string, fieldLabel: string, value: string): QuestionFact => ({
      tool: 'get', entity: 'CatalogItem', key: '99', field, value, entityLabel: 'Catalog item', fieldLabel, recordName: 'Adventurer GPS Watch',
    });
    const { chips, more } = factChips([named('AvailableStock', 'Available stock', '100'), named('MaxStockThreshold', 'Max stock threshold', '200'), named('Name', 'Name', 'Adventurer GPS Watch')]);
    expect(chips).toEqual(['Adventurer GPS Watch · #99 · Available stock 100 · Max stock threshold 200']);
    expect(more).toBe(0);
    expect(chips.join()).not.toMatch(/CatalogItem|AvailableStock|MaxStockThreshold|Name Adventurer/);
    // Without a name: the entity's label, never the class name.
    const { chips: plain } = factChips([{ ...named('AvailableStock', 'Available stock', '100'), recordName: null }]);
    expect(plain).toEqual(['Catalog item #99 · Available stock 100']);
  });

  it('the card draws them so: chips, then "+N more" as plain text, not a chip', async () => {
    const facts = [fact('CatalogItem', '99', 'Price', '199.99'), fact('A', '1', 'X', '11'), fact('B', '1', 'X', '12'), fact('C', '1', 'X', '13'), fact('D', '1', 'X', '14')];
    const wrap = (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) => {
        const u = new URL(String(i), location.href);
        if (u.pathname === '/vetoable/meta') return json(meta({ features: { changes: true, ask: true, events: false } }));
        if (u.pathname.endsWith('/questions')) return json(questionPage([questionTurn({ answer: { text: 'It is 199.99.', facts } })]));
        return inner(i, init);
      }) as typeof fetch;
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [wireChange({ canAsk: true, questionCount: 1 })], { wrap });
    await until(() => $(el, '[part=questions-toggle]'));
    await userEvent.click($(el, '[part=questions-toggle]')!);
    await until(() => $(el, '.answer .facts'));
    expect($$(el, '.answer .fact').map(text)).toEqual(['Catalog Item #99 · Price 199.99', 'A #1 · X 11', 'B #1 · X 12']);
    const rest = $(el, '[part=facts-more]')!;
    expect(text(rest)).toBe('+2 more');
    expect(rest.querySelector('code')).toBeNull();
  });
});

const outbox = {
  entity: 'IntegrationEventLogEntry',
  entityLabel: 'Integration event log entry',
  key: '+1',
  kind: 'Added',
  notice: 'Will notify: ProductPriceChanged',
  payload: '{"ProductId":99,"NewPrice":209.99}',
  fields: [
    { field: 'EventTypeName', before: null, after: 'eShop.Catalog.API.IntegrationEvents.Events.ProductPriceChangedIntegrationEvent' },
    { field: 'CreationTime', before: null, after: '2026-12-15T02:27:55.7265480Z' },
  ],
};
const price = { entity: 'CatalogItem', key: '99', kind: 'Modified', displayName: 'Adventurer GPS Watch', fields: [{ field: 'Price', before: '199.99', after: '209.99' }] };

describe('3. an event-log row on a person\'s card', () => {
  it('compact: the one diff line is the price, never the outbox row; its More details has the raw row under the technical part', async () => {
    const { el } = await mount<VetoableChange>(`<vetoable-change compact change-id="${ID}"></vetoable-change>`, [wireChange({ changes: [outbox, price] } as never)]);
    await until(() => $(el, '[part=diff-line]'));
    expect(text($(el, '[part=diff-line]'))).toMatch(/^Price/);
    await userEvent.click($(el, '[part=more-toggle]')!);
    await until(() => $(el, '[part=compact-body]'));
    const body = $(el, '[part=compact-body]')!;
    const main = body.querySelector('[part=diff]')!;
    expect(text(main)).toContain('Will notify: ProductPriceChanged');
    expect(text(main)).not.toContain('IntegrationEvent'); // no raw type name
    expect(text(main)).not.toContain('2026'); // no raw time
    expect(main.querySelectorAll('[part=diff-row]').length).toBe(1); // the price only
    expect(text(body.querySelector('[part=log-rows]'))).toContain('ProductPriceChangedIntegrationEvent');
  });
});

describe('4. dates and times in the viewer\'s zone', () => {
  it('a UTC value (seven fraction digits, no type from the server) reads as the decisions do', async () => {
    const iso = '2026-12-15T02:27:55.7265480Z';
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [
      wireChange({
        status: 'Applied',
        canApprove: false,
        decisions: [{ approverId: 'nora', approverName: 'Nora', decision: 'Approve', atUtc: '2026-12-15T02:27:50Z', reason: null, askedQuestions: 0, selfApprovalInDevelopment: false }],
        changes: [{ entity: 'Shipment', key: '7', kind: 'Modified', fields: [{ field: 'ShippedAt', before: null, after: iso, type: 'text' }, { field: 'DueAt', before: null, after: '2026-12-16T09:00:00+00:00', type: 'datetime' }] }],
      } as never),
    ]);
    await until(() => $$(el, '[part=diff-row]').length === 2);
    const [shipped, due] = $$(el, '[part=diff-row] [part=after]').map(text);
    expect(shipped).toContain(formatWhen('2026-12-15T02:27:55.726Z'));
    expect(shipped).not.toContain('T02:27');
    expect(due).toContain(formatWhen('2026-12-16T09:00:00Z'));
    const decided = text($(el, '[part=decisions] time'));
    expect(decided).toBe(formatWhen('2026-12-15T02:27:50Z')); // one format for both
  });
});

// ---- the popup ---------------------------------------------------------------------------------------------------

const many = Array.from({ length: 12 }, (_, k) => [
  message(`me${k}`, 'me', [part('text', { text: `Earlier question ${k}` })]),
  message(`ai${k}`, 'assistant', [part('text', { text: `Earlier answer ${k}. `.repeat(6) })]),
]).flat();

function chatServer(send: (b: { text: string; clientMessageId: string }) => unknown) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/meta') return json(meta({ features: { changes: true, chat: true, events: false } }));
      if (u.pathname === '/vetoable/agents/chat/conversations') return json({ items: [{ id: CONV }] });
      if (u.pathname.endsWith('/messages') && init?.method === 'POST') return json(send(JSON.parse(String(init.body))));
      if (u.pathname.endsWith('/messages')) return json({ items: many, next: null });
      return inner(i, init);
    }) as typeof fetch;
}

const reply = (lines: number) => (b: { text: string; clientMessageId: string }) => ({
  messages: [
    message(`m-${b.clientMessageId}`, 'me', [part('text', { text: b.text })], { clientMessageId: b.clientMessageId }),
    message(`a-${b.clientMessageId}`, 'assistant', [part('text', { text: Array.from({ length: lines }, (_, k) => `Line ${k} of the answer.`).join('\n') })]),
  ],
});

const openAssistant = async (send = reply(3)) => {
  const { el } = await mount<VetoableAssistant>('<vetoable-assistant console-path="/vetoable"></vetoable-assistant>', [wireChange()], { wrap: chatServer(send) });
  await until(() => $(el, '[part=launcher]'));
  await userEvent.click($(el, '[part=launcher]')!);
  const chat = $(el, 'vetoable-chat') as VetoableChat;
  await until(() => $$(chat, '[part~=message]').length >= many.length);
  return { el, chat, lane: $(chat, '.lane')! };
};

async function ask(chat: VetoableChat, words: string) {
  const box = $(chat, 'textarea') as HTMLTextAreaElement;
  await userEvent.click(box);
  await userEvent.type(box, words);
  await userEvent.keyboard('{Enter}');
}

describe('5. the popup\'s scrolling', () => {
  it('after an answer, its start is at the top: the person\'s message is whole above it, not cut; a short answer still sits at the top', async () => {
    for (const lines of [3, 40]) {
      const { chat, lane } = await openAssistant(reply(lines));
      await ask(chat, 'Why 209.99?');
      await until(() => text($$(chat, '[data-role=me]').at(-1)) .includes('Why 209.99?') && !$(chat, '[part=status]'));
      await new Promise((r) => setTimeout(r, 50));
      const mine = $$(chat, '.lane > [data-role=me]').at(-1)!;
      const turn = mine.nextElementSibling as HTMLElement;
      const top = lane.getBoundingClientRect().top;
      const at = turn.getBoundingClientRect().top - top;
      expect(at, `${lines} lines`).toBeGreaterThanOrEqual(0);
      expect(at, `${lines} lines`).toBeLessThanOrEqual(10);
      expect(mine.getBoundingClientRect().bottom, 'the question is not cut at the top edge').toBeLessThanOrEqual(top + 0.5);
      document.body.replaceChildren();
    }
  });

  it('opening More details brings it into view', async () => {
    const spy = vi.spyOn(Element.prototype, 'scrollIntoView');
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [wireChange({ changes: [outbox, price] } as never)]);
    await until(() => $(el, 'details[part=more] summary'));
    await userEvent.click($(el, 'details[part=more] summary')!);
    await until(() => spy.mock.calls.length > 0);
    expect(spy.mock.contexts.some((c) => (c as Element).classList?.contains('more-inside'))).toBe(true);
    document.body.replaceChildren();
    spy.mockClear();
    const { el: compact } = await mount<VetoableChange>(`<vetoable-change compact change-id="${ID}"></vetoable-change>`, [wireChange()]);
    await until(() => $(compact, '[part=more-toggle]'));
    await userEvent.click($(compact, '[part=more-toggle]')!);
    await until(() => spy.mock.contexts.some((c) => (c as Element).getAttribute?.('part') === 'compact-body'));
  });

  it('the card dialog locks the page behind it while open, contains its own scroll, and gives the page back on close', async () => {
    document.documentElement.style.overflow = 'clip'; // the host's own
    const { el } = await mount<HTMLElement>('<vetoable-inbox></vetoable-inbox>', [wireChange()]);
    const d = document.createElement('vetoable-change-dialog') as HTMLElement & { changeId: string; close(): void };
    d.changeId = ID;
    el.after(d);
    await until(() => d.shadowRoot?.querySelector('dialog[open]'));
    expect(document.documentElement.style.overflow).toBe('hidden');
    expect(document.documentElement.style.scrollbarGutter).toBe('stable'); // no sideways jump while locked
    expect(getComputedStyle(d.shadowRoot!.querySelector('dialog')!).overscrollBehaviorY).toBe('contain');
    d.close();
    await until(() => !d.isConnected);
    expect(document.documentElement.style.overflow).toBe('clip');
    expect(document.documentElement.style.scrollbarGutter).toBe(''); // a host that never locked keeps its own
    document.documentElement.style.removeProperty('overflow');
    // Taken out without closing: the page is given back too.
    const again = document.createElement('vetoable-change-dialog') as HTMLElement & { changeId: string };
    again.changeId = ID;
    el.after(again);
    await until(() => again.shadowRoot?.querySelector('dialog[open]'));
    expect(document.documentElement.style.overflow).toBe('hidden');
    again.remove();
    expect(document.documentElement.hasAttribute('style')).toBe(false);
  });
});

describe('6. the first click', () => {
  it('opens the panel in the click itself, even on a page so busy that no frame comes', async () => {
    const { el } = await mount<VetoableAssistant>('<vetoable-assistant console-path="/vetoable"></vetoable-assistant>', [wireChange()], { wrap: chatServer(reply(1)) });
    await until(() => $(el, '[part=launcher]'));
    vi.spyOn(window, 'requestAnimationFrame').mockImplementation(() => 0); // frames starved: the page is busy loading
    $(el, '[part=launcher]')!.dispatchEvent(new MouseEvent('click', { bubbles: true, composed: true }));
    await el.updateComplete;
    expect($(el, '[part=launcher]')!.getAttribute('aria-expanded')).toBe('true');
    const panel = $(el, '[part=panel]')!;
    expect(panel.hidden).toBe(false);
    expect(panel.dataset.state).toBe('open');
  });

  it('typing in the box never scrolls the page', async () => {
    const tall = document.createElement('div');
    tall.style.height = '4000px';
    document.body.prepend(tall);
    scrollTo(0, 700);
    const { chat } = await openAssistant();
    expect(scrollY).toBe(700);
    const box = $(chat, 'textarea') as HTMLTextAreaElement;
    await userEvent.type(box, 'A long question about the price, typed letter by letter{Shift>}{Enter}{/Shift}and a second line');
    expect(scrollY).toBe(700);
  });

  it('the console: a section link shows its section in the click, even when the host keeps the hash for itself', async () => {
    const all = meta({ features: { changes: true, records: true, chat: true, events: false } });
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [wireChange()], {
      wrap: (inner) => (async (i: RequestInfo | URL, init?: RequestInit) => (new URL(String(i), location.href).pathname === '/vetoable/meta' ? json(all) : inner(i, init))) as typeof fetch,
    });
    await until(() => $$(el, 'nav a').length > 2);
    const stop = (e: Event) => e.preventDefault(); // a host router that handles links itself: no hashchange
    document.addEventListener('click', stop);
    try {
      await userEvent.click($$(el, 'nav a').find((a) => text(a) === 'History')!);
      await until(() => $(el, 'nav a[aria-current=page]') && text($(el, 'nav a[aria-current=page]')) === 'History');
    } finally {
      document.removeEventListener('click', stop);
    }
  });
});

describe('7. the panel leaves the host\'s header', () => {
  it('64 px from the top by default; --vt-assistant-top moves it; a phone still gets the whole screen', async () => {
    await page.viewport(1280, 860);
    const { el } = await openAssistant();
    const panel = $(el, '[part=panel]')!;
    await new Promise((r) => setTimeout(r, 250)); // its 180 ms slide
    expect(panel.getBoundingClientRect().top).toBe(64);
    expect(document.elementFromPoint(1200, 32)).not.toBe(el); // the host's header band is the host's
    el.style.setProperty('--vt-assistant-top', '96px');
    expect(panel.getBoundingClientRect().top).toBe(96);
    await page.viewport(390, 844);
    expect(panel.getBoundingClientRect().top).toBe(0);
  });
});

describe('base-url on the assistant', () => {
  it('reaches its chat, as a <vetoable-root base-url> would: the chat reads /r2, not /vetoable', async () => {
    const asked: string[] = [];
    const real = window.fetch;
    vi.spyOn(window, 'fetch').mockImplementation((async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      asked.push(u.pathname);
      if (u.pathname === '/r2/meta') return json(meta({ features: { changes: true, chat: true, events: false } }));
      if (u.pathname === '/r2/agents/chat/conversations') return json({ items: [{ id: CONV }] });
      if (u.pathname.startsWith('/r2/')) return json({ items: [], next: null });
      return real(i, init);
    }) as typeof fetch);
    document.body.insertAdjacentHTML('beforeend', '<vetoable-assistant base-url="/r2"></vetoable-assistant>');
    const el = document.body.lastElementChild as VetoableAssistant;
    await until(() => $(el, 'vetoable-chat'));
    const chat = $(el, 'vetoable-chat') as VetoableChat;
    expect(chat.getAttribute('base-url')).toBe('/r2');
    await until(() => asked.includes(`/r2/agents/chat/conversations/${CONV}/messages`));
    expect(asked.filter((p) => p.startsWith('/vetoable/'))).toEqual([]);
  });
});

