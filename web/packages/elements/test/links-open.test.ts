// Sandbox QA pass 6, P7: a link to a change never does nothing. It fires vetoable-open {changeId} (cancelable); a host
// that navigates calls preventDefault, and when none did, the change opens in place, in a modal dialog with the
// ordinary card, next to the window (the same root, so the same client).
import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableRecordBadge } from '../src/records/vetoable-record-badge.js';
import type { VetoableAudit } from '../src/audit/vetoable-audit.js';
import type { VetoableChangeDialog } from '../src/change/vetoable-change-dialog.js';
import { $, $$, ID, a11y, json, mount, text, until, wireChange } from './helpers.js';
import { auditEntry, historyPage, summary } from '../../client/test/records-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

function records(state: { summary: unknown }) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname.endsWith('/summary')) return json(state.summary);
      if (u.pathname.endsWith('/history')) return json(historyPage());
      if (u.pathname === '/vetoable/audit') return json({ items: [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved')], next: null });
      return inner(i, init);
    }) as typeof fetch;
}

const dialogOf = (box: Element) => box.querySelector('vetoable-change-dialog') as VetoableChangeDialog | null;
const modal = (d: VetoableChangeDialog) => $(d, 'dialog') as HTMLDialogElement;

describe('a link opens its change in place when the host does not (P7)', () => {
  it('the badge "1 change waits": the event, then the change in a modal dialog; Close shuts it and focus returns', async () => {
    const { el, box } = await mount<VetoableRecordBadge>('<vetoable-record-badge entity="Order" key="10249"></vetoable-record-badge>', [wireChange()], {
      wrap: records({ summary: summary() }),
    });
    await until(() => $(el, '[part=badge]'));
    const opened = vi.fn();
    box.addEventListener('vetoable-open', (e) => opened((e as CustomEvent).detail));
    await userEvent.click($(el, '[part=badge]')!);
    expect(opened).toHaveBeenCalledWith({ changeId: ID, entity: 'Order', key: '10249' });
    await until(() => dialogOf(box) && $(dialogOf(box)!, 'vetoable-change'));
    const d = dialogOf(box)!;
    expect(d.previousElementSibling).toBe(el);
    expect(modal(d).open).toBe(true);
    expect(modal(d).getAttribute('aria-label')).toBe('Suggestion');
    const card = $(d, 'vetoable-change')!;
    expect(card.getAttribute('change-id')).toBe(ID);
    await until(() => text($(card, '[part=title]')) === 'Refund $49.90 · Order 10249');
    expect(await a11y(d)).toEqual([]);
    await userEvent.click($(d, '.bar button')!);
    await until(() => !dialogOf(box));
    expect(el.shadowRoot!.activeElement).toBe($(el, '[part=badge]'));
  });

  it('Escape shuts it too', async () => {
    const { el, box } = await mount<VetoableRecordBadge>('<vetoable-record-badge entity="Order" key="10249"></vetoable-record-badge>', [wireChange()], {
      wrap: records({ summary: summary() }),
    });
    await until(() => $(el, '[part=badge]'));
    await userEvent.click($(el, '[part=badge]')!);
    await until(() => dialogOf(box));
    await userEvent.keyboard('{Escape}');
    await until(() => !dialogOf(box));
  });

  it('a host that navigates (preventDefault) gets the event and no dialog', async () => {
    const { el, box } = await mount<VetoableRecordBadge>('<vetoable-record-badge entity="Order" key="10249"></vetoable-record-badge>', [wireChange()], {
      wrap: records({ summary: summary() }),
    });
    await until(() => $(el, '[part=badge]'));
    box.addEventListener('vetoable-open', (e) => e.preventDefault());
    await userEvent.click($(el, '[part=badge]')!);
    await new Promise((r) => setTimeout(r, 50));
    expect(dialogOf(box)).toBeNull();
  });

  it('a badge without a newest change opens the record history instead', async () => {
    const { el, box } = await mount<VetoableRecordBadge>('<vetoable-record-badge entity="Order" key="10249"></vetoable-record-badge>', [wireChange()], {
      wrap: records({ summary: summary({ lastChangeId: null }) }),
    });
    await until(() => $(el, '[part=badge]'));
    await userEvent.click($(el, '[part=badge]')!);
    await until(() => dialogOf(box) && $(dialogOf(box)!, 'vetoable-record-history'));
    const h = $(dialogOf(box)!, 'vetoable-record-history')!;
    expect([h.getAttribute('entity'), h.getAttribute('key')]).toEqual(['Order', '10249']);
    expect(modal(dialogOf(box)!).getAttribute('aria-label')).toBe('History of order 10249');
    await until(() => $$(h, '[part=history-item]').length === 2);
  });

  it('the audit log\'s "change 3f2b8c1e" opens the change', async () => {
    const { el, box } = await mount<VetoableAudit>('<vetoable-audit></vetoable-audit>', [wireChange()], { wrap: records({ summary: summary() }) });
    await until(() => $$(el, '[part=journal-change]').length > 0);
    await userEvent.click($$(el, '[part=journal-change]')[0]!);
    await until(() => dialogOf(box) && $(dialogOf(box)!, 'vetoable-change'));
    expect($(dialogOf(box)!, 'vetoable-change')!.getAttribute('change-id')).toBe(ID);
  });
});
