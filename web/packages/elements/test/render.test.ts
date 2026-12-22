// Review E4-3 and E4-4 on rendered windows: the card and the list in people's words, similar changes told apart, and no
// "{{" anywhere a person can read, at laptop and phone sizes.
import { afterEach, describe, expect, it } from 'vitest';
import type { VetoableChanges } from '../src/changes/vetoable-changes.js';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, $$, ID, ID2, deepText, mount, text, typedRefund, until, wireChange } from './helpers.js';

afterEach(() => {
  document.body.replaceChildren();
});

const placeholders = (id: string) =>
  wireChange({
    id,
    effects: [
      { kind: 'email', text: 'Tell ***: refund the new Refund of $86.40' },
      { kind: 'webhook', text: 'POST the new Order.Line to the shop' },
    ],
  });

describe('people words in the rendered card and list (E4-3)', () => {
  it('the card: action in words, money formatted, field labels, dates', async () => {
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [typedRefund()]);
    await until(() => $(el, '[part=title]'));
    expect(text($(el, '[part=title]'))).toBe('Refund $86.40 · Order 10249');
    const rows = $$(el, '[part=diff-row]').map((r) => text(r));
    expect(rows).toContain('Amount before: — after: $86.40');
    expect(rows).toContain('Refunded so far before: $0.00 after: $86.40');
    expect(rows).toContain('Shipped on before: Nov 2, 2026 after: Nov 2, 2026');
  });

  it('money without its own currency takes the host currency from any ancestor', async () => {
    const r = typedRefund();
    for (const c of r.changes) for (const f of c.fields as { currency?: string | null }[]) f.currency = null;
    const { el, box } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [r]);
    await until(() => $(el, '[part=title]'));
    expect(text($(el, '[part=title]'))).toBe('Refund 86.40 · Order 10249');
    box.setAttribute('currency', 'eur');
    el.requestUpdate();
    await el.updateComplete;
    expect(text($(el, '[part=title]'))).toBe('Refund €86.40 · Order 10249');
  });

  it('two similar refunds on one order read differently in the list', async () => {
    // Lists carry the summary, as the card does (ADR 0016 §14).
    const second = typedRefund({ id: ID2, summary: 'The blue vase arrived broken' });
    (second.changes[0]!.fields[0] as { after: string }).after = '49.9';
    (second.changes[0]!.fields[1] as { after: string }).after = 'The blue vase arrived broken';
    const { el } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', [typedRefund({ summary: 'Napkins never arrived' }), second]);
    await until(() => $$(el, '[part=item]').length === 2);
    const [a, b] = $$(el, '[part=item]').map((i) => [text(i.querySelector('.item-title')), text(i.querySelector('.item-summary'))]);
    expect(a).toEqual(['Refund $86.40 · Order 10249', 'Napkins never arrived']);
    expect(b).toEqual(['Refund $49.90 · Order 10249', 'The blue vase arrived broken']);
  });

  it('a server without summaries in lists (an older one): the row shows no raw value of the diff', async () => {
    const plain = (id: string, amount: string, why: string) =>
      wireChange({
        id,
        reason: null,
        changes: [
          {
            entity: 'Refund',
            key: '+1',
            kind: 'Added',
            fields: [
              { field: 'Amount', before: null, after: amount, ref: null, type: null as never },
              { field: 'Reason', before: null, after: why, ref: null, type: null as never },
            ],
          },
          { entity: 'Order', key: '10249', kind: 'Modified', fields: [{ field: 'Refunded', before: '0', after: amount, ref: null, type: null as never }] },
        ],
        title: '',
      });
    const { el } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', [plain(ID, '86.4', 'Napkins never arrived'), plain(ID2, '49.9', 'Vase broken')]);
    await until(() => $$(el, '[part=item]').length === 2);
    const items = $$(el, '[part=item]').map((i) => text(i));
    expect(items[0]).not.toContain('Napkins never arrived');
    expect(items[0]).not.toContain('Amount 86.4');
    expect($$(el, '.item-summary').map((x) => text(x)).filter(Boolean)).toEqual([]);
  });
});

describe('no "{{" anywhere a person reads (E4-4)', () => {
  it.each([1280, 360])('inbox with its card and a direct card at %i px', async (width) => {
    const { el, box } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', [placeholders(ID), placeholders(ID2)], { width });
    const direct = document.createElement('vetoable-change');
    direct.setAttribute('change-id', ID2);
    box.append(direct);
    await until(() => {
      const card = $(el, 'vetoable-change');
      return card && $(card, '[part=effects]') && $(direct, '[part=effects]');
    });
    const all = deepText(document.body);
    expect(all).toContain('the new Refund');
    expect(all).toContain('Tell ***: refund');
    expect(all).not.toContain('{{');
    expect(all).not.toContain('}}');
  });
});

describe('a field this person may not read (type masked, ADR 0016 §15)', () => {
  it('*** in the hidden style, said as "Hidden for you"; its "now" says it changed without a value', async () => {
    const change = wireChange({
      changes: [
        {
          entity: 'Customer',
          key: 'ALFKI',
          kind: 'Modified',
          fields: [
            { field: 'Email', label: 'Email', before: '***', after: '***', type: 'masked', now: '***' },
            { field: 'City', label: 'City', before: 'Berlin', after: 'Bonn' },
          ],
        },
      ],
    });
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [change]);
    await until(() => $$(el, '[part=diff-row]').length === 2);
    const [email, city] = $$(el, '[part=diff-row]');
    expect(email!.dataset.type).toBe('masked');
    const hidden = [...email!.querySelectorAll('[part=masked]')] as HTMLElement[];
    expect(hidden).toHaveLength(2);
    for (const h of hidden) {
      expect(h.title).toBe('Hidden for you');
      expect(h.querySelector('[aria-hidden=true]')!.textContent).toBe('***');
      expect(h.querySelector('.vh')!.textContent).toBe('Hidden for you');
      expect(getComputedStyle(h).color).toBe('rgb(135, 88, 0)'); // --vt-warn: hidden
    }
    expect(text(email!.querySelector('[part=now]'))).toBe('changed since (hidden for you)');
    expect(city!.querySelector('[part=masked]')).toBeNull();
    expect(text(city)).toBe('City before: Berlin after: Bonn');
  });
});

describe('a key or reference is shown verbatim (QA pass 6 P9)', () => {
  it('a field typed reference - a type this window does not know - is the value as it came, never "10,249"', async () => {
    const change = wireChange({
      changes: [
        {
          entity: 'Refund',
          key: '+1',
          kind: 'Added',
          fields: [
            { field: 'OrderId', label: 'Order', before: null, after: '10249', type: 'reference' as never, ref: 'Order' },
            { field: 'Amount', label: 'Amount', before: null, after: '12500', type: 'number' },
          ],
        },
      ],
    });
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [change]);
    await until(() => $$(el, '[part=diff-row]').length === 2);
    const [order, amount] = $$(el, '[part=diff-row]');
    expect(text(order!.querySelector('[part=after]'))).toContain('10249');
    expect(text(order)).not.toContain('10,249');
    expect(order!.dataset.type).toBe('unknown');
    expect(text(amount!.querySelector('[part=after]'))).toContain('12,500');
  });
});

