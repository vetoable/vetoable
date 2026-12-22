import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableChanges } from '../src/changes/vetoable-changes.js';
import { $, $$, ID, ID2, a11y, json, mount, problem, text, until, wireChange } from './helpers.js';

afterEach(() => {
  document.body.replaceChildren();
});

const two = () => [
  wireChange(),
  wireChange({ id: ID2, title: 'Raise credit limit · ALFKI', author: 'nora', authorName: 'Nora', authorAgent: null, initiator: 'Human', requiredApprovals: 2, createdAtUtc: '2026-12-09T09:00:00Z' }),
];
const cardIn = (el: Element) => $(el, 'vetoable-change')!;

describe('<vetoable-inbox>', () => {
  it('lists what waits for me, counts it, and opens the first change next to the list', async () => {
    const { el, server } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', [...two(), wireChange({ id: 'c3', canApprove: false })]);
    await until(() => $$(el, '[part=item]').length === 2);
    expect(server.fetch.calls.find((c) => c.url.pathname === '/vetoable/changesets')!.url.searchParams.get('view')).toBe('waiting-for-me');
    expect(text($(el, '.list-title'))).toBe('Suggestions waiting for your decision');
    expect(text($(el, '.count'))).toBe('2 suggestions wait for you');
    expect(text($$(el, '[part=item]')[1])).toContain('Raise credit limit · ALFKI');
    expect(text($$(el, '[part=item]')[1])).toContain('0 of 2 approvals');
    expect($$(el, '[part=item]')[0]!.getAttribute('aria-current')).toBe('true');
    await until(() => cardIn(el)?.getAttribute('change-id') === ID);
    expect(el.getAttribute('selected')).toBe(ID);
  });

  it('choosing another opens it inline and fires vetoable-open', async () => {
    const { el } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', two());
    await until(() => $$(el, '[part=item]').length === 2);
    const opened = vi.fn();
    el.addEventListener('vetoable-open', (e) => opened((e as CustomEvent).detail));
    await userEvent.click($$(el, '[part=item]')[1]!);
    expect(opened).toHaveBeenCalledWith({ changeId: ID2 });
    await until(() => cardIn(el).getAttribute('change-id') === ID2);
    await until(() => text($(cardIn(el), '[part=title]')) === 'Raise credit limit · ALFKI');
  });

  it('a host that navigates cancels vetoable-open: the list does not open it', async () => {
    const { el } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', two());
    await until(() => $$(el, '[part=item]').length === 2);
    el.addEventListener('vetoable-open', (e) => e.preventDefault());
    await userEvent.click($$(el, '[part=item]')[1]!);
    expect(el.getAttribute('selected')).toBe(ID);
  });

  it('after approving, the change leaves the list but its card stays with the result', async () => {
    const { el } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', two());
    await until(() => cardIn(el) && $(cardIn(el), '[data-action=approve]'));
    await userEvent.click($(cardIn(el), '[data-action=approve]')!);
    await until(() => $$(el, '[part=item]').length === 1);
    expect(text($(el, '.count'))).toBe('1 suggestion waits for you');
    expect(text($(cardIn(el), '[part=status]'))).toBe('Approved');
  });

  it('nothing waiting: says so (and the host may put its own words in slot="empty")', async () => {
    const { el } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', []);
    await until(() => $(el, '[part=empty]'));
    expect(text($(el, '[part=empty]'))).toBe('No suggestions are waiting for your decision All caught up.');
    expect($(el, '[part=empty] svg')!.getAttribute('width')).toBe('216');
    expect(cardIn(el)).toBeNull();
    expect(text($(el, '.count'))).toBe('0 suggestions wait for you');
  });

  it('a page at a time: Show more sends the cursor and adds the next page', async () => {
    const pages: Record<string, unknown> = {
      '': { items: [wireChange()], next: 'p2' },
      p2: { items: [wireChange({ id: ID2 })], next: null },
    };
    const { el } = await mount<VetoableChanges>('<vetoable-changes view="all" limit="1"></vetoable-changes>', [], {
      wrap: (inner) => ((i: RequestInfo | URL, init?: RequestInit) => {
        const u = new URL(String(i), location.href);
        return u.pathname === '/vetoable/changesets' ? Promise.resolve(json(pages[u.searchParams.get('cursor') ?? ''])) : inner(i, init);
      }) as typeof fetch,
    });
    await until(() => $$(el, '[part=item]').length === 1);
    expect(text($(el, '.count'))).toBe('1 suggestion, more below');
    expect(cardIn(el)).toBeNull(); // detail="none": the list only
    await userEvent.click([...$$(el, '.more button')][0]!);
    await until(() => $$(el, '[part=item]').length === 2);
    expect($(el, '.more')).toBeNull();
  });

  it('view="mine" and view="all" have their own words; an error is said plainly', async () => {
    const { el } = await mount<VetoableChanges>('<vetoable-changes view="mine"></vetoable-changes>', []);
    await until(() => $(el, '.empty:not(.loading)'));
    expect(text($(el, '.list-title'))).toBe('Asked by you');
    expect(text($(el, '.empty:not(.loading)'))).toBe('You have not made any suggestions.');
    el.view = 'all';
    el.status = 'Applied, Rejected';
    await until(() => text($(el, '.list-title')) === 'Suggestions');
    document.body.replaceChildren();
    const { el: bad } = await mount<VetoableChanges>('<vetoable-changes></vetoable-changes>', [], { wrap: () => (() => Promise.resolve(problem(500, 'server'))) as typeof fetch });
    await until(() => $(bad, '.alert'));
    expect(text($(bad, '.alert'))).toMatch(/Something went wrong on the server/);
  });

  it('"mine" is every request I made, decided ones too (QA pass 6 P8); a host that narrows it gets its own empty words', async () => {
    const decided = [wireChange({ status: 'Applied', canApprove: false }), wireChange({ id: ID2, status: 'Rejected', canApprove: false })];
    const { el, server } = await mount<VetoableChanges>('<vetoable-changes view="mine" detail="none"></vetoable-changes>', decided);
    await until(() => $$(el, '[part=item]').length === 2);
    const q = server.fetch.calls.find((c) => c.url.pathname === '/vetoable/changesets')!.url.searchParams;
    expect([q.get('view'), q.get('status')]).toEqual(['mine', 'Pending,Approved,Applied,Rejected,Withdrawn,Expired,Stale,Failed,Reverted']);
    expect(text($(el, '.count'))).toBe('2 suggestions');
    document.body.replaceChildren();
    const { el: open } = await mount<VetoableChanges>('<vetoable-changes view="mine" status="Pending"></vetoable-changes>', [], {});
    await until(() => $(open, '.empty:not(.loading)'));
    expect(text($(open, '.empty:not(.loading)'))).toBe('None of your suggestions are in this list.');
  });

  it('J and K move between the rows, Enter opens one; nothing is written', async () => {
    const { el, server } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', two());
    await until(() => $$(el, '[part=item]').length === 2);
    const [first, second] = $$(el, '[part=item]');
    first!.focus();
    await userEvent.keyboard('j');
    expect(el.shadowRoot!.activeElement).toBe(second);
    await userEvent.keyboard('j');
    expect(el.shadowRoot!.activeElement).toBe(second); // the last stays
    await userEvent.keyboard('k');
    expect(el.shadowRoot!.activeElement).toBe(first);
    second!.focus();
    await userEvent.keyboard('{Enter}');
    await until(() => cardIn(el)?.getAttribute('change-id') === ID2);
    expect(server.fetch.calls.some((c) => c.method === 'POST')).toBe(false);
  });

  it('is accessible and fits 360 px, light and dark', async () => {
    for (const theme of ['light', 'dark']) {
      const { el } = await mount<VetoableChanges>(`<vetoable-inbox theme="${theme}"></vetoable-inbox>`, two(), { width: 360 });
      await until(() => cardIn(el) && $(cardIn(el), '[data-action]'));
      expect(await a11y(el)).toEqual([]);
      const wrap = $(el, '.wrap')!;
      expect(getComputedStyle(wrap).gridTemplateColumns.split(' ')).toHaveLength(1);
      expect(wrap.scrollWidth).toBeLessThanOrEqual(361);
      document.body.replaceChildren();
    }
  });
});
