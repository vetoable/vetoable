// Sandbox QA pass 6, P2-P3: a card shown next to a list, or after one, is the change's own answer. Lists carry each
// effect's kind as its text, no summary, outOfDate null and no "now" (ADR 0016 §14); a list read that lands after the
// card's own read must not take those away, and a card that starts from a list copy reads its own answer.
import { afterEach, describe, expect, it } from 'vitest';
import type { VetoableChanges } from '../src/changes/vetoable-changes.js';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, $$, ID, mount, text, until, wireChange } from './helpers.js';

afterEach(() => {
  document.body.replaceChildren();
});

const EMAIL = 'Email to Laurence Lebihan: your refund of $49.90 is on its way';
const cardIn = (el: Element) => $(el, 'vetoable-change') as VetoableChange | null;
const effects = (card: Element) => $$(card, '[part=effects] li').map(text);

/** Data moved while the change waited: the server says so on the change's own answer only. */
const moved = () =>
  wireChange({
    outOfDate: true,
    changes: [{ entity: 'Order', key: '10249', kind: 'Modified', fields: [{ field: 'Refunded', label: 'Refunded on order', before: '0.00', after: '15.00', type: 'money', currency: 'USD', now: '20.00' }] }],
  });

describe("the card is the change's own answer, in every mode (P2)", () => {
  it('the inbox opens its only change with the email text, and a later list read does not take it away', async () => {
    const { el, server } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', [wireChange()]);
    await until(() => cardIn(el) && effects(cardIn(el)!).length === 1 && effects(cardIn(el)!)[0] !== 'email');
    expect(effects(cardIn(el)!)).toEqual([EMAIL]);
    // The list's item says only "email"; it is read again after the card's own answer.
    expect(server.fetch.calls.some((c) => c.url.pathname === `/vetoable/changesets/${ID}`)).toBe(true);
    await el.refresh();
    await cardIn(el)!.updateComplete;
    expect(effects(cardIn(el)!)).toEqual([EMAIL]);
  });

  it.each(['', 'compact'])('a card%s opened after the list read its own answer', async (attr) => {
    const { el, box } = await mount<VetoableChanges>('<vetoable-changes detail="none"></vetoable-changes>', [wireChange()]);
    await until(() => $$(el, '[part=item]').length === 1);
    const card = document.createElement('vetoable-change') as VetoableChange;
    card.setAttribute('change-id', ID);
    if (attr) card.setAttribute(attr, '');
    box.append(card);
    if (attr) {
      // The compact card shows its effects under More details.
      await until(() => $(card, '[part=more-toggle]'));
      ($(card, '[part=more-toggle]') as HTMLButtonElement).click();
    }
    await until(() => effects(card)[0] === EMAIL);
    await el.refresh();
    await card.updateComplete;
    expect(effects(card)).toEqual([EMAIL]);
  });
});

describe('data moves while waiting (P3)', () => {
  it('the inbox card says out of date, shows the value now and offers Approve anyway - also after the list is read again', async () => {
    const { el } = await mount<VetoableChanges>('<vetoable-inbox></vetoable-inbox>', [moved()]);
    await until(() => cardIn(el) && $(cardIn(el)!, '[data-out-of-date]'));
    const check = () => {
      const card = cardIn(el)!;
      expect($(card, '[part=status]')!.dataset.status).toBe('out-of-date');
      expect(text($(card, '[part=now]'))).toBe('now $20.00');
      expect($$(card, '[part=actions] button').map(text)).toContain('Approve anyway');
    };
    check();
    await el.refresh();
    await cardIn(el)!.updateComplete;
    check();
  });
});
