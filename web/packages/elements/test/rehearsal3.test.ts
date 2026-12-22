// What the third eShop rehearsal showed, each fixed and held here (real Chromium, trusted input):
//  3. a reason shortened at a sentence or a word, never mid-word, its whole text kept (title, screen reader, full card);
//  4. the first click on ✦ while the host's view transition covers the page;
//  5. markdown emphasis in the AI's chat text drawn as text, never as a link or HTML;
//  6. the Log folds one suggestion's questions into one row that opens.
import { afterEach, describe, expect, it } from 'vitest';
import { page, userEvent } from 'vitest/browser';
import type { VetoableAssistant } from '../src/assistant/vetoable-assistant.js';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import type { VetoableChat } from '../src/chat/vetoable-chat.js';
import { shortReason } from '../src/change/describe.js';
import { journalRows } from '../src/audit/journal.js';
import { $, $$, ID, json, mount, text, until, wireChange } from './helpers.js';
import { CONV, message, meta, part } from '../../client/test/chat-fixtures.js';
import { auditEntry, verifyOk } from '../../client/test/records-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
  document.getElementById('vt-style')?.remove();
});

const REASON =
  'Pre-weekend demand is selling the Adventurer GPS Watch quickly. Restocking 50 units brings stock from 100 to 150, under the 200-unit cap, so it stays in stock.';

describe('3. a reason, short where it must be, whole where it can be', () => {
  it('cuts at the last sentence end within the limit, else at a word, with an ellipsis; never mid-word', () => {
    expect(shortReason(REASON)).toBe('Pre-weekend demand is selling the Adventurer GPS Watch quickly. …');
    const one = 'Restocking fifty units brings stock from one hundred to one hundred and fifty, under the two hundred unit cap that the store keeps';
    const cut = shortReason(one);
    expect(cut.endsWith('…')).toBe(true);
    expect(one.startsWith(cut.slice(0, -1))).toBe(true);
    expect(one[cut.length - 1]).toBe(' '); // the next character was a space: a whole word was kept
    expect(shortReason('Short reason.')).toBe('Short reason.');
  });

  it('a list row and a compact card show it short with the whole text as their title and to a screen reader; the full card shows it all', async () => {
    const c = wireChange({ summary: REASON } as never);
    const { el } = await mount<HTMLElement>('<vetoable-inbox></vetoable-inbox>', [c]);
    await until(() => $(el, '[part=item-summary]'));
    const row = $(el, '[part=item-summary]')!;
    expect(row.getAttribute('title')).toBe(REASON);
    expect(text(row.querySelector('[aria-hidden=true]'))).toBe('Pre-weekend demand is selling the Adventurer GPS Watch quickly. …');
    expect(text(row.querySelector('.vh'))).toBe(REASON);
    document.body.replaceChildren();
    const { el: compact } = await mount<VetoableChange>(`<vetoable-change compact change-id="${ID}"></vetoable-change>`, [c]);
    await until(() => $(compact, '.compact-line [title]'));
    expect($(compact, '.compact-line [title]')!.getAttribute('title')).toBe(REASON);
    document.body.replaceChildren();
    const { el: full } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [c]);
    await until(() => $(full, '[part=summary]'));
    expect(text($(full, '[part=summary]'))).toBe(REASON);
  });
});

describe('4. the first click while a view transition covers the page', () => {
  it('a click over ✦ that lands on <html> (the transition\'s snapshot is on top) opens the panel', async () => {
    await page.viewport(1280, 860);
    const wrap = (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) => {
        const u = new URL(String(i), location.href);
        if (u.pathname === '/vetoable/meta') return json(meta({ features: { changes: true, chat: true, events: false } }));
        if (u.pathname === '/vetoable/agents/chat/conversations') return json({ items: [], next: null });
        return inner(i, init);
      }) as typeof fetch;
    const { el } = await mount<VetoableAssistant>('<vetoable-assistant console-path="/vetoable"></vetoable-assistant>', [wireChange()], { wrap });
    await until(() => $(el, '[part=launcher]'));
    // A long transition, as a host's @view-transition gives on a page-to-page navigation.
    const style = document.createElement('style');
    style.id = 'vt-style';
    style.textContent = '::view-transition-group(*), ::view-transition-old(*), ::view-transition-new(*) { animation-duration: 4s; }';
    document.head.append(style);
    const vt = (document as Document & { startViewTransition: (f: () => void) => { ready: Promise<void>; skipTransition: () => void } }).startViewTransition(() => {});
    await vt.ready;
    const hits: string[] = [];
    const seen = (e: Event) => hits.push((e.composedPath()[0] as Element).localName);
    document.addEventListener('click', seen, true);
    const r = $(el, '[part=launcher]')!.getBoundingClientRect();
    await userEvent.click(document.documentElement, { position: { x: r.left + r.width / 2, y: r.top + r.height / 2 }, force: true } as never);
    document.removeEventListener('click', seen, true);
    vt.skipTransition();
    expect(hits[0]).toBe('html'); // the click did land on the page's root, as in eShop
    expect($(el, '[part=launcher]')!.getAttribute('aria-expanded')).toBe('true');
    // A click on the root anywhere else is the host's.
    $(el, '[part=close]')!.click();
    await until(() => $(el, '[part=launcher]')!.getAttribute('aria-expanded') === 'false');
    await userEvent.click(document.documentElement, { position: { x: 20, y: 20 }, force: true } as never);
    expect($(el, '[part=launcher]')!.getAttribute('aria-expanded')).toBe('false');
  });
});

describe('5. markdown in the AI\'s chat text', () => {
  it('bold, italic and bullets are drawn as text; links, images, HTML and code stay the text they are', async () => {
    const hostile = [
      '- **Restock:** add 50 units, from *100* to 150.',
      '- **Price:** raise it to 209.99 __now__',
      '# Heading',
      '[click](https://evil.test) ![img](https://evil.test/p.png) <a href="https://evil.test">a</a> <img src=x onerror=alert(1)> **<b>x</b>**',
      '2 * 3 * 4 and snake_case_name stay as they are.',
    ].join('\n');
    const wrap = (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) => {
        const u = new URL(String(i), location.href);
        if (u.pathname === '/vetoable/meta') return json(meta());
        if (u.pathname === '/vetoable/agents/chat/conversations') return json({ items: [{ id: CONV }], next: null });
        if (u.pathname.endsWith('/messages'))
          return json({ items: [message('m1', 'me', [part('text', { text: '**mine** stays' })]), message('a1', 'assistant', [part('text', { text: hostile })])], next: null });
        return inner(i, init);
      }) as typeof fetch;
    const { el } = await mount<VetoableChat>('<vetoable-chat></vetoable-chat>', [wireChange()], { wrap });
    await until(() => $(el, '[data-role=assistant] [part=chat-text]'));
    const said = $(el, '[data-role=assistant] [part=chat-text]')!;
    expect([...said.querySelectorAll('strong')].map((s) => s.textContent)).toEqual(['Restock:', 'Price:', 'now', '<b>x</b>']);
    expect([...said.querySelectorAll('em')].map((s) => s.textContent)).toEqual(['100']);
    expect(said.querySelectorAll('a, img, b, button, script, [onerror]').length).toBe(0); // nothing acts or loads
    const t = said.textContent!;
    expect(t).toContain('• Restock: add 50 units');
    expect(t).not.toContain('**');
    expect(t).not.toContain('# Heading');
    expect(t).toContain('[click](https://evil.test)');
    expect(t).toContain('<img src=x onerror=alert(1)>');
    expect(t).toContain('2 * 3 * 4 and snake_case_name');
    expect(text($(el, '[data-role=me] [part=chat-text]'))).toBe('**mine** stays'); // a person's words as typed
  });
});

describe('6. the Log folds a suggestion\'s questions', () => {
  it('one suggestion\'s Asked/Answered next to each other are one row, "2 questions asked", that opens to every entry', async () => {
    const other = '9c1d2e3f-4a5b-4c6d-8e7f-0a1b2c3d4e5f';
    const items = [
      auditEntry(1, 'Proposed'),
      auditEntry(2, 'Asked', { actor: 'marcus', actorName: 'marcus' }),
      auditEntry(3, 'Answered', { actor: 'marcus', actorName: 'marcus' }),
      auditEntry(4, 'Asked', { actor: 'marcus', actorName: 'marcus' }),
      auditEntry(5, 'Answered', { actor: 'marcus', actorName: 'marcus' }),
      auditEntry(6, 'Asked', { actor: 'nora', actorName: 'nora', changeSetId: other }),
      auditEntry(7, 'Approved'),
    ];
    expect(journalRows(items as never).map((r) => (r.kind === 'entry' ? r.e.event : `${r.asked}q/${r.entries.length}`))).toEqual(['Proposed', '2q/4', 'Asked', 'Approved']);
    const wrap = (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) => {
        const u = new URL(String(i), location.href);
        if (u.pathname === '/vetoable/audit') return json({ items, next: null });
        if (u.pathname === '/vetoable/audit/verify') return json({ ...verifyOk(7), entries: items.map((e) => ({ seq: e.seq, state: 'ok' })) });
        return inner(i, init);
      }) as typeof fetch;
    const { el } = await mount<HTMLElement>('<vetoable-audit></vetoable-audit>', [], { wrap });
    await until(() => $(el, '[part~=journal-group]'));
    const group = $(el, '[part~=journal-group]')!;
    expect(text(group.querySelector('summary .what'))).toBe('2 questions asked');
    const details = group.querySelector('details')!;
    expect(details.open).toBe(false);
    expect(group.querySelectorAll('li[part=journal-entry]').length).toBe(4); // every entry is there, folded
    await userEvent.click(group.querySelector('summary')!);
    await until(() => details.open);
    expect([...group.querySelectorAll('li[part=journal-entry] .what')].map((w) => w.textContent)).toHaveLength(4);
    // The top-level rows: Proposed, the group, nora's lone question (another suggestion), Approved.
    expect($$(el, 'ol.journal:not(.inner) > li').length).toBe(4);
  });

  it('J and K step over a folded group as one row, landing on it; open, they go through its entries', async () => {
    const other = '9c1d2e3f-4a5b-4c6d-8e7f-0a1b2c3d4e5f';
    const m = { actor: 'marcus', actorName: 'marcus' };
    const items = [
      auditEntry(1, 'Proposed'),
      auditEntry(2, 'Asked', m),
      auditEntry(3, 'Answered', m),
      auditEntry(4, 'Asked', m),
      auditEntry(5, 'Answered', m),
      auditEntry(6, 'Asked', { actor: 'nora', actorName: 'nora', changeSetId: other }),
      auditEntry(7, 'Approved'),
    ];
    const wrap = (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) => {
        const u = new URL(String(i), location.href);
        if (u.pathname === '/vetoable/audit') return json({ items, next: null });
        if (u.pathname === '/vetoable/audit/verify') return json({ ...verifyOk(7), entries: items.map((e) => ({ seq: e.seq, state: 'ok' })) });
        return inner(i, init);
      }) as typeof fetch;
    const { el } = await mount<HTMLElement>('<vetoable-audit></vetoable-audit>', [], { wrap });
    await until(() => $(el, '[part~=journal-group]'));
    const top = $$(el, 'ol.journal:not(.inner) > li');
    const group = $(el, '[part~=journal-group]')!;
    const focused = () => el.shadowRoot!.activeElement;
    top[0]!.focus();
    await userEvent.keyboard('j');
    expect(focused()).toBe(group); // onto the folded group itself
    await userEvent.keyboard('j');
    expect(focused()).toBe(top[2]); // past its four folded entries, to the next row
    await userEvent.keyboard('k');
    expect(focused()).toBe(group);
    await userEvent.click(group.querySelector('summary')!);
    await until(() => group.querySelector('details')!.open);
    group.focus();
    await userEvent.keyboard('j');
    expect(focused()).toBe(group.querySelector('ol.inner > li')); // open: into its entries
  });
});
