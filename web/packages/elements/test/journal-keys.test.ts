// The record and audit windows in the visual spec (§4): the badge as a status pill with its stage icon, journal rows
// with an icon and the time on the right, J/K between entries, "/" to the audit search - none of it writes.
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableAudit } from '../src/audit/vetoable-audit.js';
import type { VetoableRecordBadge } from '../src/records/vetoable-record-badge.js';
import { $, $$, json, mount, until, wireChange } from './helpers.js';
import { auditEntry, summary } from '../../client/test/records-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

const server = (inner: typeof fetch) =>
  (async (i: RequestInfo | URL, init?: RequestInit) => {
    const u = new URL(String(i), location.href);
    if (u.pathname.endsWith('/summary')) return json(summary());
    if (u.pathname === '/vetoable/audit') return json({ items: [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved'), auditEntry(3, 'Applied')], next: null });
    return inner(i, init);
  }) as typeof fetch;

describe('records and the audit log in the visual spec', () => {
  it('the badge is a status pill with the review stage icon', async () => {
    const { el } = await mount<VetoableRecordBadge>('<vetoable-record-badge entity="Order" key="10249"></vetoable-record-badge>', [wireChange()], { wrap: server });
    await until(() => $(el, '[part=badge]'));
    expect($(el, '[part=badge] svg.stage')!.getAttribute('data-stage')).toBe('review');
    expect(getComputedStyle($(el, '[part=badge]')!).borderTopLeftRadius).toBe('6px');
  });

  it('journal rows: the stage icon, ✦ or initials; who · what; the time on the right; the last 8 of the fingerprint', async () => {
    const { el } = await mount<VetoableAudit>('<vetoable-audit></vetoable-audit>', [], { wrap: server });
    await until(() => $$(el, '[part=journal-entry]').length === 3);
    const rows = $$(el, '[part=journal-entry]');
    expect(rows.map((r) => r.querySelector('.ic svg')?.getAttribute('data-stage') ?? r.querySelector('.ic')!.textContent!.trim())).toEqual(['propose', 'PR', 'apply']);
    expect(rows.every((r) => r.lastElementChild!.localName === 'time')).toBe(true);
    expect(rows[1]!.querySelector('.seq')!.textContent).toContain('fingerprint aaaaaaaa');
  });

  it('J and K move between entries; "/" goes to the search; typing "/" in a field is text', async () => {
    const { el, server: s } = await mount<VetoableAudit>('<vetoable-audit></vetoable-audit>', [], { wrap: server });
    await until(() => $$(el, '[part=journal-entry]').length === 3);
    const rows = $$(el, '[part=journal-entry]');
    expect(rows.map((r) => r.tabIndex)).toEqual([0, -1, -1]);
    rows[0]!.focus();
    await userEvent.keyboard('jj');
    expect(el.shadowRoot!.activeElement).toBe(rows[2]);
    await userEvent.keyboard('k');
    expect(el.shadowRoot!.activeElement).toBe(rows[1]);
    await userEvent.keyboard('/');
    const first = $(el, '.search input') as HTMLInputElement;
    expect(el.shadowRoot!.activeElement).toBe(first);
    await userEvent.keyboard('sam/x');
    expect(first.value).toBe('sam/x');
    expect(s.fetch.calls.some((c) => c.method === 'POST')).toBe(false);
  });
});
