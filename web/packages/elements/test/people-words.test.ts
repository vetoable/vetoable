// E2's people's words in the windows (ADR 0016 §18-19; sandbox QA pass 6 P4, P5, P9, P18).
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, $$, ID, json, mount, text, until, wireChange } from './helpers.js';

afterEach(() => {
  document.body.replaceChildren();
});

const card = (c: ReturnType<typeof wireChange>) => mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [c]);
const buttons = (el: Element) => $$(el, '[part=actions] button').map(text);

describe('Take back (P4)', () => {
  it('offered only when canTakeBack; with the right but no way back, the server says why', async () => {
    const sent = { code: 'messages-sent', params: {}, text: 'It can’t be taken back: the customer was already emailed.' };
    const { el } = await card(wireChange({ status: 'Applied', canApprove: false, canRevert: true, canTakeBack: false, noTakeBack: sent }));
    await until(() => $(el, '[part=no-take-back]'));
    expect(text($(el, '[part=no-take-back]'))).toBe('It can’t be taken back: the customer was already emailed.');
    expect(buttons(el)).not.toContain('Take back');
    document.body.replaceChildren();

    const { el: can } = await card(wireChange({ status: 'Applied', canApprove: false, canRevert: true, canTakeBack: true }));
    await until(() => $(can, '[part=actions]'));
    expect(buttons(can)).toContain('Take back');
    expect($(can, '[part=no-take-back]')).toBeNull();
  });

  it('nobody without the right reads why not', async () => {
    const { el } = await card(wireChange({ status: 'Applied', canApprove: false, canRevert: false, noTakeBack: null }));
    await until(() => $(el, '[part=reason]'));
    expect($(el, '[part=no-take-back]')).toBeNull();
    expect(buttons(el)).not.toContain('Take back');
  });
});

describe('what the system decided (P18)', () => {
  it('a stale change shows the server\'s outcome, never as "Reason given"; a rejecter\'s words are theirs', async () => {
    const { el } = await card(
      wireChange({
        status: 'Stale',
        canApprove: false,
        reason: 'Data changed since approval; propose again.',
        statusReason: { code: 'data-changed', params: {}, text: 'The data changed while it waited, so nothing was applied.' },
      }),
    );
    await until(() => $(el, '[part=reason]'));
    expect(text($(el, '[part=reason]'))).toBe('The data changed while it waited, so nothing was applied.');
    expect(text(el.shadowRoot!.querySelector('.card'))).not.toMatch(/Reason given|since approval/);
    document.body.replaceChildren();

    const reject = { approverId: 'priya', approverName: 'Priya Raman', decision: 'Reject' as const, atUtc: '2026-12-09T10:05:00Z', reason: 'Looks like a scam', askedQuestions: 0, selfApprovalInDevelopment: false };
    const { el: rejected } = await card(wireChange({ status: 'Rejected', canApprove: false, reason: 'Looks like a scam', decisions: [reject] }));
    await until(() => $(rejected, '.decisions'));
    expect(text($(rejected, '.decisions li'))).toContain('Priya Raman rejected');
    expect(text($(rejected, '.decisions li'))).toContain('Reason given: Looks like a scam');
    expect(text($(rejected, '[part=reason]'))).toBe('Nothing was changed.'); // after "Rejected" in the one status line;
  });
});

describe('records by their label (P9)', () => {
  it('"Order line 4", never "OrderLine 4"; a reference to a new row reads "the new refund"', async () => {
    const { el } = await card(
      wireChange({
        changes: [
          { entity: 'OrderLine', entityLabel: 'Order line', key: '4', kind: 'Modified', fields: [{ field: 'Qty', label: 'Quantity', before: '2', after: '1' }] },
          { entity: 'Refund', entityLabel: 'Refund', key: '+1', kind: 'Added', fields: [{ field: 'Amount', before: null, after: '49.90' }] },
          { entity: 'Note', entityLabel: 'Note', key: '+2', kind: 'Added', fields: [{ field: 'RefundId', label: 'Refund', before: null, after: '+1', ref: 'Refund' }] },
        ],
      }),
    );
    await until(() => $$(el, '.rowhead th').length === 3);
    expect($$(el, '.rowhead th').map(text)).toEqual(['Order line 4', 'Refund (new)', 'Note (new)']);
    expect(text($(el, '.ref'))).toBe('(the new refund)');
    expect(text(el.shadowRoot!.querySelector('.card'))).not.toContain('OrderLine');
  });
});

describe('an event-log row in one line, effects nobody delivers (ADR 0021)', () => {
  it('"Will notify: ProductPriceChanged" is the row on the card; its raw fields and payload wait under More details', async () => {
    const { el } = await card(
      wireChange({
        status: 'Applied',
        effects: [{ kind: 'publish', text: 'Publish the price change of 99' }],
        deliveryNote: 'Effects will not be sent: background delivery is off.',
        changes: [
          {
            entity: 'IntegrationEventLogEntry', entityLabel: 'Integration event log entry', key: '+1', kind: 'Added',
            notice: 'Will notify: ProductPriceChanged', payload: '{"Id":"(set when applied)","NewPrice":189.99}',
            fields: [{ field: 'EventTypeName', before: null, after: 'ProductPriceChangedIntegrationEvent' }],
          },
        ],
      }),
    );
    await until(() => $$(el, '[part=notice]').length === 1);
    expect(text($(el, '[part=notice]'))).toContain('Will notify: ProductPriceChanged');
    // Rehearsal 2: no raw outbox row in the diff a person reads - only its one line.
    const diff = $(el, '.body [part=diff], [part=diff]')!;
    expect(diff.querySelectorAll('[part=diff-row]').length).toBe(0);
    expect(text(diff)).not.toContain('ProductPriceChangedIntegrationEvent');
    // Under More details (folded), as written: the fields and what it sends.
    const more = $(el, 'details[part=more]') as HTMLDetailsElement;
    expect(more.open).toBe(false);
    const raw = more.querySelector('[part=log-rows]')!;
    expect(raw.querySelectorAll('[part=diff-row]').length).toBe(1);
    expect(text(raw)).toContain('ProductPriceChangedIntegrationEvent');
    const details = raw.querySelector('[part=payload]') as HTMLDetailsElement;
    expect(text(details)).toContain('"NewPrice":189.99');
    expect(text($(el, '[part=delivery-note]'))).toBe('Effects will not be sent: background delivery is off.');
  });
});

describe('Withdraw asks first, like Reject (P19)', () => {
  it('one click only opens the question; Keep it closes it; Withdraw (a click) withdraws', async () => {
    const { el, server } = await card(wireChange({ canApprove: false, canWithdraw: true }));
    await until(() => $(el, '[part=actions]'));
    const opener = $$(el, '[part=actions] button').find((b) => text(b) === 'Withdraw…')!;
    expect(opener.hasAttribute('data-action')).toBe(false); // not a write
    await userEvent.click(opener);
    await until(() => $(el, '.withdraw-form'));
    expect(text($(el, '#withdraw-q'))).toBe('Withdraw this request?');
    expect(server.fetch.calls.some((c) => c.method === 'POST')).toBe(false);
    await userEvent.click($$(el, '.withdraw-form button').find((b) => text(b) === 'Keep it')!);
    await until(() => !$(el, '.withdraw-form'));
    expect(server.fetch.calls.some((c) => c.method === 'POST')).toBe(false);

    await userEvent.click($$(el, '[part=actions] button').find((b) => text(b) === 'Withdraw…')!);
    await until(() => $(el, '.withdraw-form [data-action=withdraw]'));
    await userEvent.click($(el, '.withdraw-form [data-action=withdraw]')!);
    await until(() => server.fetch.calls.some((c) => c.method === 'POST' && c.url.pathname.endsWith('/withdraw')));
    await until(() => $(el, '.card[data-status=withdrawn]'));
    expect($(el, '.withdraw-form')).toBeNull();
  });

  it('the confirm button is a write only by its own click: a script click is refused', async () => {
    const { el, server } = await card(wireChange({ canApprove: false, canWithdraw: true }));
    await until(() => $(el, '[part=actions]'));
    await userEvent.click($$(el, '[part=actions] button').find((b) => text(b) === 'Withdraw…')!);
    await until(() => $(el, '.withdraw-form [data-action=withdraw]'));
    ($(el, '.withdraw-form [data-action=withdraw]') as HTMLButtonElement).click();
    await until(() => $(el, '[role=alert]'));
    expect(server.fetch.calls.some((c) => c.method === 'POST')).toBe(false);
  });
});

describe('QA pass 7 leftovers', () => {
  it('P9: the record history is titled by the entity label - "History of order line 4"', async () => {
    const line = wireChange({ changes: [{ entity: 'OrderLine', entityLabel: 'Order line', key: '4', kind: 'Modified', fields: [{ field: 'Qty', before: '2', after: '1' }] }] });
    const page = (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) =>
        new URL(String(i), location.href).pathname.endsWith('/history') ? json({ items: [{ change: line, audit: [] }], next: null }) : inner(i, init)) as typeof fetch;
    const { el } = await mount<HTMLElement>('<vetoable-record-history entity="OrderLine" key="4"></vetoable-record-history>', [], { wrap: page });
    await until(() => text($(el, '.list-title')) === 'History of order line 4');
  });
});

