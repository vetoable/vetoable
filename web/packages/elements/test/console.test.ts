// <vetoable-console> (ADR 0016 §20): the sections /meta allows, hash routes over the windows themselves, a read-only
// viewer for auditors, the staff and sign-in states, the phone layout, axe.
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableConsole } from '../src/console/vetoable-console.js';
import { sectionsFor } from '../src/console/vetoable-console.js';
import { $, $$, a11y, json, mount, text, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';
import { agentSees, profiles } from '../../client/test/agents-fixtures.js';
import { auditEntry } from '../../client/test/records-fixtures.js';
import { runSummary } from '../../client/test/runs-fixtures.js';

const ALL = { changes: true, records: true, audit: true, agentRuns: true, agents: true, chat: true, events: false };
const AUDITOR = meta({ features: ALL, can: { readAudit: true, viewAgentRuns: true, administer: true } });
const asked: { url: URL; headers: Headers; method: string }[] = [];

function server(m: unknown) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      asked.push({ url: u, headers: new Headers(init?.headers), method: init?.method ?? 'GET' });
      const p = u.pathname;
      if (p === '/vetoable/meta') return json(m);
      if (p === '/vetoable/audit') return json({ items: [auditEntry(1, 'Proposed')], next: null });
      if (p === '/vetoable/agents/runs') return json({ items: [runSummary()], next: null });
      if (p === '/vetoable/agents') return json(profiles());
      if (/\/view$/.test(p)) return json(agentSees());
      return inner(i, init);
    }) as typeof fetch;
}

afterEach(() => {
  document.body.replaceChildren();
  history.replaceState(null, '', location.pathname + location.search);
  asked.length = 0;
});

const open = (m: unknown, attrs = '', width?: number) => mount<VetoableConsole>(`<vetoable-console ${attrs}></vetoable-console>`, [wireChange()], { wrap: server(m), width });
const nav = (el: Element) => $$(el, 'nav a').map(text);
const go = async (el: Element, href: string) => {
  location.hash = href;
  await until(() => $(el, 'nav a[aria-current=page]')?.getAttribute('href') === href.replace(/\/(mine|done)$/, ''));
};
const STAFF = meta({ features: ALL }); // a person: no admin rights

describe('<vetoable-console>', () => {
  it('three items for everyone; Admin, under a line, only with its rights; each route shows its window', async () => {
    const { el } = await open(AUDITOR);
    await until(() => nav(el).length === 6);
    expect(nav(el)).toEqual(['Inbox', 'Assistant', 'History', 'What the assistant sees', 'Assistant activity', 'Log integrity & export']);
    expect(text($(el, '[part=admin]'))).toBe('Admin');
    expect($(el, 'main vetoable-inbox')).not.toBeNull(); // Inbox · Waiting for you by default
    for (const [href, tag] of [
      ['#/history', 'vetoable-changes[view=all][status="Applied,Rejected,Withdrawn,Stale"]'],
      ['#/assistant', 'vetoable-chat'],
      ['#/admin/agents', 'vetoable-agents'],
      ['#/admin/activity', 'vetoable-agent-runs:not([mine])'],
      ['#/admin/log', 'vetoable-audit'],
      ['#/inbox', 'vetoable-inbox'],
    ]) {
      await go(el, href!);
      await until(() => $(el, `main ${tag}`));
    }
  });

  it('a person without admin rights: Inbox, Assistant, History - no Admin at all; their own conversations in Assistant', async () => {
    const { el } = await open(STAFF);
    await until(() => nav(el).length === 3);
    expect(nav(el)).toEqual(['Inbox', 'Assistant', 'History']);
    expect($(el, '[part=admin]')).toBeNull();
    await go(el, '#/assistant');
    await until(() => $(el, 'main vetoable-agent-runs[mine]'));
    expect(sectionsFor(STAFF as never, false)).toEqual(['inbox', 'assistant', 'history']);
    expect(sectionsFor(meta({ features: { changes: true } }) as never, false)).toEqual(['inbox', 'history']);
    expect(sectionsFor(null, false)).toEqual(['inbox']);
    // Each Admin item by its own right.
    const only = (can: Record<string, boolean>) => sectionsFor(meta({ features: ALL, can: { readAudit: false, viewAgentRuns: false, administer: false, ...can } }) as never, false);
    expect(only({ readAudit: true })).toEqual(['inbox', 'assistant', 'history', 'admin-log']);
    expect(only({ viewAgentRuns: true })).toEqual(['inbox', 'assistant', 'history', 'admin-activity']);
    expect(only({ administer: true })).toEqual(['inbox', 'assistant', 'history', 'admin-agents']);
  });

  it('Inbox: Waiting for you · Asked by you · Done, each its list', async () => {
    const { el } = await open(STAFF);
    await until(() => $(el, '[part=tabs]'));
    expect($$(el, '[part=tabs] a').map(text)).toEqual(['Waiting for you', 'Asked by you', 'Done']);
    await go(el, '#/inbox/mine');
    await until(() => $(el, 'main vetoable-changes[view=mine]'));
    expect($(el, '[part=tabs] a[aria-current=page]')!.textContent).toBe('Asked by you');
    await go(el, '#/inbox/done');
    await until(() => $(el, 'main vetoable-changes[view=all][status="Approved,Applied,Rejected,Withdrawn,Stale,Expired,Failed"]'));
  });

  it('Assistant: my earlier conversations when the server lists them; one opens in the chat', async () => {
    const list = { items: [{ id: 'c_now', title: 'Raise the watch price' }, { id: 'c_old', title: 'Refund the vase', createdAtUtc: '2026-12-01T09:00:00Z' }], next: null };
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [wireChange()], {
      wrap: (inner) => (async (i: RequestInfo | URL, init?: RequestInit) => {
        const p = new URL(String(i), location.href).pathname;
        if (p === '/vetoable/meta') return json(STAFF);
        if (p === '/vetoable/agents/chat/conversations') return json(list);
        if (p.endsWith('/messages')) return json({ items: [], next: null });
        return inner(i, init);
      }) as typeof fetch,
    });
    location.hash = '#/assistant';
    await until(() => $(el, '[part=earlier]'));
    expect($$(el, '[part=conversation]').map(text)).toEqual(['Refund the vase']); // the newest is the chat itself
    expect($(el, 'vetoable-agent-runs')).toBeNull();
    ($(el, '[part=earlier]') as HTMLDetailsElement).open = true;
    await userEvent.click($(el, '[part=conversation]')!);
    await until(() => ($(el, 'vetoable-chat') as unknown as { conversationId: string }).conversationId === 'c_old');
  });

  it('"Open in Inbox" lands on that suggestion: #/inbox/{id}', async () => {
    const second = '77777777-7777-4777-8777-777777777777';
    location.hash = `#/inbox/${second}`;
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [wireChange(), wireChange({ id: second, title: 'Restock · Adventurer GPS Watch · #99' })], { wrap: server(STAFF) });
    await until(() => $(el, 'main vetoable-inbox')?.getAttribute('selected') === second); // not the first, which it would open itself
    expect($(el, '[part=tabs] a[aria-current=page]')!.textContent).toBe('Waiting for you');
  });

  it('who is signed in, from /meta, on the right of the heading', async () => {
    const { el } = await open(meta({ features: ALL, me: { id: 'marcus', name: 'Marcus', kind: 'person', staff: true } }));
    await until(() => $(el, '[part=me]'));
    expect(text($(el, '[part=me]'))).toBe('Signed in as Marcus');
  });

  it('an old link lands where its window is now', async () => {
    location.hash = '#/approvals';
    const { el } = await open(AUDITOR);
    await until(() => $(el, 'main vetoable-inbox'));
    for (const [old, tag] of [['#/chat', 'vetoable-chat'], ['#/log', 'vetoable-audit'], ['#/agents', 'vetoable-agents']]) {
      location.hash = old!;
      await until(() => $(el, `main ${tag}`));
    }
  });

  it('read-only: no Assistant, a "Read-only" mark, no write button', async () => {
    const { el } = await open(AUDITOR, 'read-only heading="Northwind approvals" app-path="/"');
    await until(() => nav(el).length === 5);
    expect(nav(el)).not.toContain('Assistant');
    expect(text($(el, '[part=heading]'))).toBe('Northwind approvalsRead-only');
    expect($(el, '[part=back]')!.getAttribute('href')).toBe('/');
    const inbox = $(el, 'vetoable-inbox')!;
    await until(() => $(inbox, 'vetoable-change') && $($(inbox, 'vetoable-change')!, '[part=title]'));
    expect($($(inbox, 'vetoable-change')!, '[data-action]')).toBeNull();
  });

  it('not staff, or signed out: says so, shows no window', async () => {
    const { el } = await open(meta({ me: { id: 'shopper', name: 'Ann', kind: 'person', staff: false } }));
    await until(() => text($(el, 'main')) === 'This is only available to staff.');
    expect($(el, 'main vetoable-inbox')).toBeNull();
    document.body.replaceChildren();
    const { el: out } = await open(meta({ me: null }));
    await until(() => text($(out, 'main')) === 'Sign in to use this.');
  });

  it('a phone: the navigation is a row of tabs; nothing sideways; a tab is a link to its route', async () => {
    const { el } = await open(AUDITOR, '', 390);
    await until(() => nav(el).length === 6);
    expect(getComputedStyle($(el, 'nav ul')!).display).toBe('flex');
    expect($(el, '.console')!.scrollWidth).toBeLessThanOrEqual(391);
    // More items to the right: the strip fades at its edge; scrolled to the end, it does not.
    const strip = $(el, 'nav')!;
    expect(getComputedStyle(strip).maskImage).not.toBe('none');
    strip.scrollLeft = strip.scrollWidth;
    strip.dispatchEvent(new Event('scroll'));
    await until(() => strip.hasAttribute('data-end'));
    expect(getComputedStyle(strip).maskImage).toBe('none');
    await userEvent.click($$(el, 'nav a')[2]!);
    await until(() => $(el, 'main vetoable-changes[view=all]'));
  });

  it('axe in light and dark', async () => {
    for (const theme of ['light', 'dark']) {
      const { el } = await open(AUDITOR, `theme="${theme}"`);
      await until(() => nav(el).length === 6 && $(el, 'main vetoable-inbox'));
      expect(await a11y(el), theme).toEqual([]);
      document.body.replaceChildren();
    }
  });
});
