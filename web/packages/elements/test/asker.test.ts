// The person who asks (product map §1, §6): Priya cannot approve her own suggestion, so her Inbox has nothing to decide
// - it says her suggestion waits and leads to Asked by you; and the bell tells her when Marcus decides it.
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableConsole } from '../src/console/vetoable-console.js';
import type { VetoableBell } from '../src/bell/vetoable-bell.js';
import { $, $$, a11y, json, mount, text, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';

const PRIYA = meta({ features: { changes: true, chat: true }, me: { id: 'priya', name: 'Priya', kind: 'person', staff: true } });
const withMeta = (m: unknown) => (inner: typeof fetch) =>
  (async (i: RequestInfo | URL, init?: RequestInit) =>
    new URL(String(i), location.href).pathname === '/vetoable/meta' ? json(m) : inner(i, init)) as typeof fetch;

const hers = () => wireChange({ title: 'Restock · Adventurer GPS Watch · #99', actionLabel: 'Restock', authorName: 'Priya', canApprove: false, canWithdraw: true } as never);
const rejected = (reason: string | null, version = 3) =>
  wireChange({
    id: '33333333-3333-4333-8333-333333333333',
    status: 'Rejected',
    version,
    actionLabel: 'Restock',
    authorName: 'Priya',
    canApprove: false,
    decisions: [{ approverId: 'marcus', approverName: 'Marcus', decision: 'Reject', atUtc: '2026-12-14T10:00:00Z', reason }],
  } as never);

beforeEach(() => localStorage.clear());
afterEach(() => {
  document.body.replaceChildren();
  history.replaceState(null, '', location.pathname + location.search);
  localStorage.clear();
});

describe('Priya, who asks', () => {
  it('her Inbox says there is nothing to decide but her suggestion waits, and leads to Asked by you, where it is', async () => {
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [hers()], { wrap: withMeta(PRIYA) });
    const inbox = () => $(el, 'vetoable-inbox');
    await until(() => inbox() && $(inbox()!, '[part=empty-mine]'));
    expect(text($(inbox()!, '[part=empty-mine]'))).toMatch(/^Nothing to decide.*1 of your suggestions is waiting for someone else\..*See them in Asked by you →$/);
    expect(text($(inbox()!, '[part=empty-mine]'))).not.toContain('All caught up');
    await userEvent.click($(inbox()!, '[part=to-mine]')!);
    await until(() => location.hash === '#/inbox/mine' && $(el, 'main vetoable-changes[view=mine]'));
    const mine = $(el, 'main vetoable-changes[view=mine]')!;
    await until(() => $$(mine, '[part=item]').length === 1);
    expect(text($$(mine, '[part=item]')[0])).toContain('Restock · Adventurer GPS Watch');
  });

  it('an approver with nothing to decide and nothing of their own: just "Nothing waits"', async () => {
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [], { wrap: withMeta(PRIYA) });
    await until(() => $(el, 'vetoable-inbox') && $($(el, 'vetoable-inbox')!, '.empty, .il, [part=empty]'));
    expect($($(el, 'vetoable-inbox')!, '[part=empty-mine]')).toBeNull();
  });

  it('axe AA on her screens - Inbox with nothing to decide, Asked by you with the card, History - in light and dark', async () => {
    for (const theme of ['light', 'dark'])
      for (const hash of ['#/inbox', '#/inbox/mine', '#/history']) {
        location.hash = hash;
        const changes = hash === '#/history' ? [rejected('Not before the sale')] : [hers()];
        const { el } = await mount<VetoableConsole>(`<vetoable-console theme="${theme}"></vetoable-console>`, changes, { wrap: withMeta(PRIYA) });
        await until(() => {
          const list = $(el, 'main vetoable-inbox, main vetoable-changes');
          return list && ($(list, '[part=empty-mine]') || ($(list, 'vetoable-change') && $($(list, 'vetoable-change')!, '[part=status-line]')));
        }, 4000);
        expect(await a11y(el), `${hash} ${theme}`).toEqual([]);
        document.body.replaceChildren();
      }
  });

  it('the bell tells her "Marcus rejected your restock: “…”"; once seen, this browser remembers', async () => {
    const { el } = await mount<VetoableBell>('<vetoable-bell></vetoable-bell>', [rejected('Not before the sale')], { wrap: withMeta(PRIYA) });
    const button = () => $(el, '[part=bell]') as HTMLButtonElement;
    await until(() => button() && text($(el, '[part=count]')) === '1');
    expect(button().getAttribute('aria-label')).toBe('1 new decision on your suggestions');
    await userEvent.click(button());
    await until(() => $(el, '[part=bell-news]'));
    expect(text($(el, '[part=bell-news]'))).toBe('Marcus rejected your restock: “Not before the sale”');
    expect(JSON.parse(localStorage.getItem('vetoable-bell-seen:/vetoable:priya')!)).toEqual(['33333333-3333-4333-8333-333333333333:3']);
    expect(await a11y(el)).toEqual([]);
    document.body.replaceChildren();
    // Seen: no count the next time; a later version (a new decision) is news again.
    const { el: again } = await mount<VetoableBell>('<vetoable-bell></vetoable-bell>', [rejected('Not before the sale')], { wrap: withMeta(PRIYA) });
    await until(() => $(again, '[part=bell]'));
    await new Promise((r) => setTimeout(r, 50));
    expect($(again, '[part=count]')).toBeNull();
    document.body.replaceChildren();
    const { el: later } = await mount<VetoableBell>('<vetoable-bell></vetoable-bell>', [rejected(null, 4)], { wrap: withMeta(PRIYA) });
    await until(() => text($(later, '[part=count]')) === '1');
  });
});
