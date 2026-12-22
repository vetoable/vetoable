// One <vetoable-inbox> is a whole approvals page (the founder, after the eShop trial: "everything is scattered"): the
// list and the chosen change side by side on a wide screen, the change staying in view; on a narrow one the list, then
// the change with Back. And the card says first why it was proposed - or, when the app gave no reason, says that.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableChanges } from '../src/changes/vetoable-changes.js';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, $$, ID, ID2, mount, text, until, wireChange } from './helpers.js';

afterEach(() => {
  document.body.replaceChildren();
});

const two = () => [wireChange({ summary: 'Napkins never arrived' }), wireChange({ id: ID2, title: 'Restock · Catalog item 1' })];
const shown = (e: Element | null) => !!e && getComputedStyle(e).display !== 'none' && e.getClientRects().length > 0;
const card = (el: Element) => $(el, 'vetoable-change') as VetoableChange | null;

describe('one tag is the approvals page', () => {
  it('wide: the list and the chosen change side by side; the change stays in view (sticky); no Back', async () => {
    const { el } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', two(), { width: 1100 });
    await until(() => card(el) && $(card(el)!, '[part=actions]'));
    expect(shown($(el, '.list'))).toBe(true);
    expect(shown($(el, '.detail'))).toBe(true);
    expect(getComputedStyle($(el, '.detail')!).position).toBe('sticky');
    expect(shown($(el, '.back'))).toBe(false);
    expect(parseFloat(getComputedStyle($(el, '.wrap')!).maxWidth)).toBe(1180);
  });

  it('narrow: the list first; a row opens its change with Back; Back returns to the list, on that row', async () => {
    const { el } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', two(), { width: 390 });
    await until(() => $$(el, '[part=item]').length === 2);
    expect(shown($(el, '.list'))).toBe(true);
    expect(shown($(el, '.detail'))).toBe(false);
    await userEvent.click($$(el, '[part=item]')[1]!);
    await until(() => shown($(el, '.detail')));
    expect(shown($(el, '.list'))).toBe(false);
    expect(el.shadowRoot!.activeElement).toBe($(el, '.back'));
    expect(card(el)!.getAttribute('change-id')).toBe(ID2);
    await userEvent.click($(el, '.back')!);
    await until(() => shown($(el, '.list')));
    expect(shown($(el, '.detail'))).toBe(false);
    expect(el.shadowRoot!.activeElement).toBe($$(el, '[part=item]')[1]);
  });
});

describe("the card's first line: why", () => {
  it('the reason the app passed, under the title', async () => {
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [wireChange({ summary: 'Napkins never arrived' })]);
    await until(() => $(el, '[part=summary]'));
    expect(text($(el, '[part=summary]'))).toBe('Napkins never arrived');
    expect($(el, '[part=title]')!.nextElementSibling).toBe($(el, '[part=summary]'));
  });

  it('none passed: the approver reads a quiet "No reason given"; the developer gets the advice once per action, in the console', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const { el, box } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [wireChange({ summary: null, action: 'test.no-reason' }), wireChange({ id: ID2, summary: null, action: 'test.no-reason' })]);
    await until(() => $(el, '[part=summary]'));
    const second = document.createElement('vetoable-change');
    second.setAttribute('change-id', ID2);
    box.append(second);
    await until(() => $(second, '[part=summary]'));
    expect(warn.mock.calls.filter((c) => String(c[0]).includes('has no reason'))).toHaveLength(1);
    expect(String(warn.mock.calls.find((c) => String(c[0]).includes('has no reason'))![0])).toMatch(/pass a free-text reason/);
    warn.mockRestore();
    expect(text($(el, '[part=summary]'))).toBe('No reason given');
    expect($(el, '[part=summary]')!.hasAttribute('data-missing')).toBe(true);
    expect(getComputedStyle($(el, '[part=summary]')!).fontStyle).toBe('italic');
  });
});
