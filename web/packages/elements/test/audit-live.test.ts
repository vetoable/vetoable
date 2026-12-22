// Sandbox QA pass 6, P6: the audit log follows the event stream like the other windows - a decision elsewhere shows up
// without a reload, keeps the search, and a check of the log no longer stands for a log that grew.
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableAudit } from '../src/audit/vetoable-audit.js';
import { $, $$, json, mount, problem, text, until } from './helpers.js';
import { auditEntry, verifyOk } from '../../client/test/records-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

function log(state: { entries: unknown[]; fail?: boolean; queries: URLSearchParams[]; verify?: unknown }) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/audit') {
        state.queries.push(u.searchParams);
        return state.fail ? problem(500, 'server') : json({ items: state.entries, next: null });
      }
      if (u.pathname === '/vetoable/audit/verify') return json(state.verify ?? verifyOk(state.entries.length));
      return inner(i, init);
    }) as typeof fetch;
}

describe('<vetoable-audit> follows the stream (P6)', () => {
  it('a decision elsewhere shows up by itself, with the same search; a check of the smaller log is cleared', async () => {
    const state = { entries: [auditEntry(1, 'Proposed')] as unknown[], queries: [] as URLSearchParams[], fail: false };
    const { el, client } = await mount<VetoableAudit>('<vetoable-audit change-set="c1"></vetoable-audit>', [], { wrap: log(state) });
    await until(() => $$(el, '[part=journal-entry]').length === 1);
    await userEvent.click($(el, '.tools button')!);
    await until(() => $(el, '[part=verify]'));

    state.entries = [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved'), auditEntry(3, 'Applied')];
    await client.refreshAll(); // what a change event does
    await until(() => $$(el, '[part=journal-entry]').length === 3);
    expect(text($(el, '.count'))).toBe('3 entries');
    expect($(el, '[part=verify]')).toBeNull();
    expect(state.queries.at(-1)!.get('changeSet')).toBe('c1');
    expect($(el, '.loading')).toBeNull();

    // A failed re-read keeps what is shown; nothing changed is not re-rendered as new.
    state.fail = true;
    await client.refreshAll();
    await new Promise((r) => setTimeout(r, 50));
    expect($$(el, '[part=journal-entry]')).toHaveLength(3);
    expect($(el, '.alert')).toBeNull();
  });

  it('stops following when it leaves the page', async () => {
    const state = { entries: [auditEntry(1, 'Proposed')] as unknown[], queries: [] as URLSearchParams[] };
    const { el, client } = await mount<VetoableAudit>('<vetoable-audit></vetoable-audit>', [], { wrap: log(state) });
    await until(() => $$(el, '[part=journal-entry]').length === 1);
    el.remove();
    const n = state.queries.length;
    await client.refreshAll();
    await new Promise((r) => setTimeout(r, 50));
    expect(state.queries).toHaveLength(n);
  });
});

describe('<vetoable-audit>: the whole log checked (QA pass 7 P13)', () => {
  it("marks the changed entry from the answer's problems, and what follows it as not checked", async () => {
    const verify = {
      intact: false,
      checked: 3,
      firstBroken: 2,
      problems: [{ code: 'entry-changed', changeSetId: 'c1', seq: 2, text: 'Entry 2 was changed after it was written.' }],
      entries: [],
    };
    const state = { entries: [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved'), auditEntry(3, 'Applied')] as unknown[], queries: [] as URLSearchParams[], verify };
    const { el } = await mount<VetoableAudit>('<vetoable-audit></vetoable-audit>', [], { wrap: log(state) });
    await until(() => $$(el, '[part=journal-entry]').length === 3);
    expect($$(el, '[part=journal-entry]').map((li) => li.dataset.state)).toEqual([undefined, undefined, undefined]);
    await userEvent.click($(el, '.tools button')!);
    await until(() => $(el, '[part=journal-entry][data-state=broken]'));
    const rows = $$(el, '[part=journal-entry]');
    expect(rows.map((li) => li.dataset.state)).toEqual([undefined, 'broken', 'unchecked']);
    expect(text(rows[1]!.querySelector('.state'))).toBe('This entry was changed after it was written');
    expect(getComputedStyle(rows[1]!).boxShadow).toContain('rgb(180, 35, 41)'); // highlighted in --vt-danger
  });

  it('a stored suggestion that is not what its entries say: no entry is marked, and the line says what differs in the server words (ADR 0029)', async () => {
    const said = 'The stored diff of c1 is not the one that was proposed: its fingerprint is not the one the Proposed entry recorded.';
    const verify = { intact: false, checked: 2, firstBroken: null, problems: [{ code: 'suggestion-changed', changeSetId: 'c1', seq: 1, text: said, element: 'diff' }], entries: [] };
    const state = { entries: [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved')] as unknown[], queries: [] as URLSearchParams[], verify };
    const { el } = await mount<VetoableAudit>('<vetoable-audit></vetoable-audit>', [], { wrap: log(state) });
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    await userEvent.click($(el, '.tools button')!);
    await until(() => $(el, '[part=verify][data-intact=no]'));
    expect(text($(el, '[part=verify] p'))).toBe('The log does not verify: see what differs below.'); // never "the first changed entry is ?"
    expect(text($(el, '[part=verify] li'))).toBe(said);
  });
});

