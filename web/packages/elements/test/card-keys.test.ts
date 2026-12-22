// The card's keys (visual spec, check 6; the founder's rule for Approve): A pressed twice approves - the first trusted A
// on the focused card arms it ("Press A again to approve $49.90", said to screen readers too), the second within 2 s on
// the same version writes, through the gesture guard. Another key, focus leaving, 2 s, or a new version disarm it; a
// held key never counts. R opens Reject's reason step. A mouse click on Approve stays one click.
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import { VetoableChange } from '../src/change/vetoable-change.js';
import { $, ID, ID2, mount, text, until, wireChange } from './helpers.js';

const ARM = VetoableChange.ARM_MS;
afterEach(() => {
  document.body.replaceChildren();
  VetoableChange.ARM_MS = ARM;
});

const card = async (over = {}, extra: ReturnType<typeof wireChange>[] = []) => {
  const m = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [wireChange(over), ...extra]);
  await until(() => $(m.el, '[data-action=approve]'));
  return m;
};
const posts = (server: { fetch: { calls: { method: string; url: URL }[] } }) => server.fetch.calls.filter((c) => c.method === 'POST').map((c) => c.url.pathname.split('/').pop());
const focus = (el: Element) => ($(el, '.card') as HTMLElement).focus();
const approve = (el: Element) => text($(el, '[data-action=approve]'));
const said = (el: Element) => text(el.shadowRoot!.querySelector('[role=status][aria-live=polite]'));
const pause = (ms: number) => new Promise((r) => setTimeout(r, ms));

describe("the card's keys", () => {
  it('the buttons show their keys where there is a keyboard', async () => {
    const { el } = await card();
    expect($(el, '[data-action=approve] kbd')!.textContent).toBe('A');
    // Without a typed amount, the armed button names the change by its title.
    focus(el);
    await userEvent.keyboard('a');
    await until(() => approve(el) === 'Press A again to approve Refund $49.90 · Order 10249');
    expect($(el, 'button[data-key=r] kbd')!.textContent).toBe('R');
  });

  it('A once arms and says so; A again approves: one write', async () => {
    const money = { entity: 'Refund', key: '+1', kind: 'Added' as const, fields: [{ field: 'Amount', before: null, after: '49.90', type: 'money' as const, currency: 'USD' }] };
    const { el, server } = await card({ changes: [money] });
    focus(el);
    await userEvent.keyboard('a');
    await until(() => approve(el) === 'Press A again to approve $49.90');
    expect(said(el)).toBe('Press A again to approve $49.90');
    expect(posts(server)).toEqual([]);
    await userEvent.keyboard('a');
    await until(() => posts(server).length === 1);
    expect(posts(server)).toEqual(['approve']);
  });

  it('out of date, A twice presses "Approve anyway"', async () => {
    const { el, server } = await card({ outOfDate: true });
    focus(el);
    await userEvent.keyboard('aa');
    await until(() => posts(server).length === 1);
    expect(posts(server)).toEqual(['approve']);
  });

  it('the second A after the wait only arms again', async () => {
    VetoableChange.ARM_MS = 150;
    const { el, server } = await card();
    focus(el);
    await userEvent.keyboard('a');
    await pause(250);
    expect(approve(el)).toBe('Approve');
    await userEvent.keyboard('a');
    await until(() => approve(el).startsWith('Press A again'));
    expect(posts(server)).toEqual([]);
  });

  it('a key held down never counts: it arms once and writes nothing', async () => {
    const { el, server } = await card();
    focus(el);
    await userEvent.keyboard('{a>4/}');
    await pause(50);
    expect(posts(server)).toEqual([]);
    expect(approve(el).startsWith('Press A again')).toBe(true);
  });

  it('another key, or the focus moving away (a click elsewhere), disarms', async () => {
    const { el, server } = await card();
    focus(el);
    await userEvent.keyboard('ax');
    expect(approve(el)).toBe('Approve');
    await userEvent.keyboard('a');
    await until(() => approve(el).startsWith('Press A again'));
    const elsewhere = document.createElement('button');
    elsewhere.textContent = 'elsewhere';
    document.body.append(elsewhere);
    await userEvent.click(elsewhere);
    await until(() => approve(el) === 'Approve');
    focus(el);
    await userEvent.keyboard('a');
    await pause(50);
    expect(posts(server)).toEqual([]);
  });

  it('A on one card, then A on another, approves nothing', async () => {
    const { el, box, server } = await card({}, [wireChange({ id: ID2, title: 'Refund $12.00 · Order 10250' })]);
    const other = document.createElement('vetoable-change') as VetoableChange;
    other.setAttribute('change-id', ID2);
    box.append(other);
    await until(() => $(other, '[data-action=approve]'));
    focus(el);
    await userEvent.keyboard('a');
    focus(other);
    await userEvent.keyboard('a');
    await pause(50);
    expect(posts(server)).toEqual([]);
    expect(approve(el)).toBe('Approve');
  });

  it('a new version disarms', async () => {
    const { el, server, client } = await card();
    focus(el);
    await userEvent.keyboard('a');
    await until(() => approve(el).startsWith('Press A again'));
    server.set(wireChange({ version: 2, approvals: 0 }));
    await client.refreshAll();
    await until(() => approve(el) === 'Approve');
    await userEvent.keyboard('a');
    await pause(50);
    expect(posts(server)).toEqual([]);
  });

  it('a script cannot arm or press A: its A, then a person\'s, only arms', async () => {
    const { el, server } = await card();
    focus(el);
    $(el, '.card')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'a', bubbles: true, composed: true }));
    expect(approve(el)).toBe('Approve');
    await userEvent.keyboard('a');
    await until(() => approve(el).startsWith('Press A again'));
    $(el, '.card')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'a', bubbles: true, composed: true }));
    await pause(50);
    expect(posts(server)).toEqual([]);
  });

  it('a mouse click on Approve is still one click', async () => {
    const { el, server } = await card();
    await userEvent.click($(el, '[data-action=approve]')!);
    await until(() => posts(server).length === 1);
  });

  it('R opens the reason step and rejects nothing; typing in it is text, not keys', async () => {
    const { el, server } = await card();
    focus(el);
    await userEvent.keyboard('r');
    await until(() => $(el, '#reason'));
    ($(el, '#reason') as HTMLInputElement).focus();
    await userEvent.keyboard('a broken vase');
    expect(($(el, '#reason') as HTMLInputElement).value).toBe('a broken vase');
    expect(posts(server)).toEqual([]);
  });

  it('nothing happens without the focus in the card or with Ctrl', async () => {
    const { el, server } = await card();
    const outside = document.createElement('button');
    document.body.append(outside);
    outside.focus();
    await userEvent.keyboard('aa');
    focus(el);
    await userEvent.keyboard('{Control>}a{/Control}{Control>}a{/Control}');
    await pause(50);
    expect(posts(server)).toEqual([]);
  });
});
