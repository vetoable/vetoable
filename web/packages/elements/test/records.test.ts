import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableRecordBadge } from '../src/records/vetoable-record-badge.js';
import type { VetoableRecordHistory } from '../src/records/vetoable-record-history.js';
import { $, $$, ID, ID2, a11y, deepText, json, mount, problem, text, until } from './helpers.js';
import { auditEntry, historyPage, summary, verifyBroken, verifyOk } from '../../client/test/records-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

/** A server for the record endpoints in front of the change endpoints; `state` can be changed by a test. */
function records(state: { summary?: unknown; summaryStatus?: number; history?: (cursor: string | null) => unknown; historyStatus?: number; verify?: (id: string | null) => Response }) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname.endsWith('/summary')) return state.summaryStatus ? problem(state.summaryStatus, 'not-found') : json(state.summary ?? summary());
      if (u.pathname.endsWith('/history'))
        return state.historyStatus ? problem(state.historyStatus, 'not-found') : json((state.history ?? (() => historyPage()))(u.searchParams.get('cursor')));
      if (u.pathname.endsWith('/audit/verify')) return (state.verify ?? (() => json(verifyOk())))(u.searchParams.get('changeSet'));
      return inner(i, init);
    }) as typeof fetch;
}

const badge = (state: Parameters<typeof records>[0] = {}, attrs = 'entity="Order" key="10249"') =>
  mount<VetoableRecordBadge>(`<vetoable-record-badge ${attrs}></vetoable-record-badge>`, [], { wrap: records(state) });

describe('<vetoable-record-badge>', () => {
  it.each([
    [{ waiting: 1 }, 'waiting', '1 suggestion waits'],
    [{ waiting: 3 }, 'waiting', '3 suggestions wait'],
    [{ waiting: 100, capped: true }, 'waiting', '100+ suggestions wait'],
    [{ waiting: 0, approved: 1 }, 'approved', '1 approved, not applied yet'],
    [{ waiting: 0, approved: 2 }, 'approved', '2 approved, not applied yet'],
  ])('%j → %s: "%s"', async (s, kind, words) => {
    const { el } = await badge({ summary: summary(s) });
    await until(() => $(el, '[part=badge]'));
    expect(text($(el, '[part=badge]'))).toBe(words);
    expect($(el, '[part=badge]')!.dataset.kind).toBe(kind);
    expect($(el, '[part=badge]')!.getAttribute('aria-label')).toBe(`${words} on Order 10249`);
    expect(el.hasAttribute('empty')).toBe(false);
  });

  it('nothing open, or a record the person may not read (404): nothing at all, quietly', async () => {
    const errors = vi.fn();
    document.addEventListener('vetoable-error', errors);
    const { el } = await badge({ summary: summary({ waiting: 0 }) });
    await until(() => el.hasAttribute('empty'));
    expect($(el, '[part=badge]')).toBeNull();
    const { el: hidden } = await badge({ summaryStatus: 404 });
    await until(() => hidden.hasAttribute('empty'));
    expect(errors).not.toHaveBeenCalled();
    const { el: broken } = await badge({ summaryStatus: 500 });
    await until(() => errors.mock.calls.length === 1);
    expect($(broken, '[part=badge]')).toBeNull();
    document.removeEventListener('vetoable-error', errors);
  });

  it('appears by itself when a change comes, and goes when it is decided', async () => {
    const state = { summary: summary({ waiting: 0 }) };
    const { el, client } = await badge(state);
    await until(() => el.hasAttribute('empty'));
    state.summary = summary({ waiting: 1 });
    await client.refreshAll(); // what an event or a poll does
    await until(() => $(el, '[part=badge]'));
    state.summary = summary({ waiting: 0 });
    await client.refreshAll();
    await until(() => el.hasAttribute('empty'));
  });

  it('choosing it fires vetoable-open with the newest change and the record', async () => {
    const { el } = await badge();
    await until(() => $(el, '[part=badge]'));
    const opened = vi.fn();
    el.addEventListener('vetoable-open', (e) => opened((e as CustomEvent).detail));
    await userEvent.click($(el, '[part=badge]')!);
    expect(opened).toHaveBeenCalledWith({ changeId: ID, entity: 'Order', key: '10249' });
  });

  it('a composite key is sent escaped and read out by its parts', async () => {
    const seen: string[] = [];
    const { el } = await mount<VetoableRecordBadge>('<vetoable-record-badge entity="UserRole" key="a\\,b,admin"></vetoable-record-badge>', [], {
      wrap: (inner) => {
        const answer = records({})(inner);
        return ((i: RequestInfo | URL, init?: RequestInit) => {
          const u = new URL(String(i), location.href);
          if (u.pathname.endsWith('/summary')) seen.push(u.searchParams.get('key') ?? '');
          return answer(i, init);
        }) as typeof fetch;
      },
    });
    await until(() => $(el, '[part=badge]'));
    expect(seen[0]).toBe('a\\,b,admin');
    expect($(el, '[part=badge]')!.getAttribute('aria-label')).toBe('1 suggestion waits on UserRole a,b · admin');
  });

  it('no entity or key: nothing, and no request', async () => {
    const { el, server } = await badge({}, 'entity="Order"');
    await el.updateComplete;
    expect($(el, '[part=badge]')).toBeNull();
    expect(server.fetch.calls.filter((c) => c.url.pathname.includes('/records/'))).toHaveLength(0);
  });

  it.each(['light', 'dark'])('axe finds nothing (%s)', async (theme) => {
    const { el } = await badge({}, `entity="Order" key="10249" theme="${theme}"`);
    await until(() => $(el, '[part=badge]'));
    expect(await a11y(el)).toEqual([]);
  });
});

const history = (state: Parameters<typeof records>[0] = {}, opts: { width?: number } = {}) =>
  mount<VetoableRecordHistory>('<vetoable-record-history entity="Order" key="10249"></vetoable-record-history>', [], { ...opts, wrap: records(state) });

describe('<vetoable-record-history>', () => {
  it("the record's changes newest first, each with what it changes and its audit log in people's words", async () => {
    const { el } = await history();
    await until(() => $$(el, '[part=history-item]').length === 2);
    expect(text($(el, '.list-title'))).toBe('History of order 10249');
    const [first, second] = $$(el, '[part=history-item]');
    expect(text(first!.querySelector('.title'))).toBe('Refund $49.90 · Order 10249');
    expect(text(first!.querySelector('[part=status]'))).toBe('Waiting for you');
    expect(text(second!.querySelector('[part=status]'))).toBe('Applied');
    expect(first!.querySelector('details [part=diff]')).not.toBeNull();
    const entries = [...second!.querySelectorAll('[part=journal-entry]')].map((e) => text(e));
    expect(entries[0]).toMatch(/Sam Ortiz through Northwind Assistant asked for it entry 2 · fingerprint aaaaaaaa/);
    expect(entries[1]).toMatch(/Priya Raman approved entry 3/);
    expect(entries[2]).toMatch(/Vetoable applied it entry 4/);
  });

  it('Check the log: intact marks every entry; a tampered chain says where, by code', async () => {
    const { el, server } = await history({ verify: (id) => (id === ID2 ? json(verifyBroken()) : json(verifyOk(1))) });
    await until(() => $$(el, '[part=history-item]').length === 2);
    const [first, second] = $$(el, '[part=history-item]');
    await userEvent.click(first!.querySelector('button.btn')!);
    await until(() => first!.querySelector('[part=verify]'));
    expect(text(first!.querySelector('[part=verify]'))).toBe('The log is intact: 1 entry checked.');
    await userEvent.click(second!.querySelector('button.btn')!);
    await until(() => second!.querySelector('[part=verify]'));
    expect(text(second!.querySelector('[part=verify]'))).toBe('The log was tampered with: the first changed entry is 3. Entry 3 was changed after it was written.');
    const states = [...second!.querySelectorAll('[part=journal-entry]')].map((e) => (e as HTMLElement).dataset.state);
    expect(states).toEqual(['ok', 'broken', 'unchecked']);
    expect(text(second!.querySelectorAll('[part=journal-entry]')[1])).toContain('changed after it was written');
    // Verify is a read: no gesture, no write.
    expect(server.fetch.calls.every((c) => c.method === 'GET')).toBe(true);
  });

  it('a verify the server refuses is said plainly; an unknown problem code shows the server text', async () => {
    const odd = { ...verifyBroken(), problems: [{ code: 'something-new', changeSetId: ID, seq: null, text: 'Something new went wrong.' }] };
    let refuse = true;
    const { el } = await history({ verify: () => (refuse ? problem(403, 'forbidden') : json(odd)) });
    await until(() => $$(el, '[part=history-item]').length === 2);
    const item = $$(el, '[part=history-item]')[0]!;
    await userEvent.click(item.querySelector('button.btn')!);
    await until(() => item.querySelector('.alert'));
    expect(text(item.querySelector('.alert'))).toBe('This is only available to staff.');
    refuse = false;
    await userEvent.click(item.querySelector('button.btn')!);
    await until(() => item.querySelector('[part=verify]'));
    expect(text(item.querySelector('[part=verify]'))).toContain('Something new went wrong.');
  });

  it('pages: Show more sends the cursor', async () => {
    const { el } = await history({
      history: (cursor) =>
        cursor ? { items: [{ change: { ...historyPage().items[1]!.change, id: 'c3' }, audit: [auditEntry(9, 'Proposed', { changeSetId: 'c3' })] }], next: null } : historyPage('n2'),
    });
    await until(() => $$(el, '[part=history-item]').length === 2);
    await userEvent.click($(el, '.more button')!);
    await until(() => $$(el, '[part=history-item]').length === 3);
    expect($(el, '.more')).toBeNull();
  });

  it('a record the person may not read; a record with no changes; an error', async () => {
    const { el } = await history({ historyStatus: 404 });
    await until(() => $(el, '.empty[role=status]'));
    expect(text($(el, '.empty'))).toBe('This suggestion is no longer available to you.');
    const { el: none } = await history({ history: () => ({ items: [], next: null }) });
    await until(() => text($(none, '.empty:not(.loading)')) === 'No suggestions for this record yet.');
    const { el: bad } = await history({ historyStatus: 500 });
    await until(() => $(bad, '.alert'));
  });

  it('choosing a change fires vetoable-open; a new change on the record shows up by itself', async () => {
    const state: Parameters<typeof records>[0] = { history: () => ({ items: [historyPage().items[0]], next: null }) };
    const { el, client } = await history(state);
    await until(() => $$(el, '[part=history-item]').length === 1);
    const opened = vi.fn();
    el.addEventListener('vetoable-open', (e) => opened((e as CustomEvent).detail));
    await userEvent.click($(el, '.title')!);
    expect(opened).toHaveBeenCalledWith({ changeId: ID });
    state.history = () => historyPage();
    await client.refreshAll();
    await until(() => $$(el, '[part=history-item]').length === 2);
  });

  it.each([1280, 360])('accessible, no "{{", nothing sideways at %i px', async (width) => {
    const { el } = await history({}, { width });
    await until(() => $$(el, '[part=history-item]').length === 2);
    $$(el, 'details').forEach((d) => ((d as HTMLDetailsElement).open = true));
    expect(await a11y(el)).toEqual([]);
    expect(deepText(el)).not.toContain('{{');
    const box = $(el, '.history')!;
    expect(box.scrollWidth).toBeLessThanOrEqual(box.clientWidth + 1);
  });
});
