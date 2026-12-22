import { describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, $$, a11y, ID, mount, text, until, wireChange } from './helpers.js';

const placeholder = '(set when applied)';
const title = { entity: 'Ledger', key: '1', kind: 'Modified', fields: [{ field: 'Title', before: 'old', after: 'new' }] };
const stamped = (key: string, entity = 'Ledger') => ({
  entity,
  entityLabel: entity,
  key,
  kind: 'Modified',
  stampedOnly: true,
  fields: [
    { field: 'LastModified', before: placeholder, after: placeholder },
    { field: 'ExpiresAt', before: placeholder, after: placeholder },
  ],
});
// A stamp from empty to set is a change (a deletion): stampedOnly is false, so it is never folded.
const deleted = { entity: 'Ledger', key: '9', kind: 'Modified', fields: [{ field: 'DeletedAt', before: null, after: placeholder }] };

describe('ADR 0028 §3: rows that only get their change time updated are one folded line per entity', () => {
  it('shows the other rows, folds the stamped-only ones into a button with the count in its text, and opens them', async () => {
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [
      wireChange({ changes: [title, stamped('2'), stamped('3'), stamped('4'), deleted] } as never),
    ]);
    await until(() => $(el, '[part=diff]'));
    const visibleRows = $$(el, '[part=diff] tbody.rec').filter((b) => !(b as HTMLElement).hidden);
    expect(visibleRows.length).toBe(2); // the title change and the deletion
    const toggle = $(el, '[part=stamped-toggle]') as HTMLButtonElement;
    expect(text(toggle)).toBe('3 more Ledger records only get their last-edited time or person updated');
    expect($$(el, '[part=stamped-toggle]').length).toBe(1); // one line for the entity type
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(toggle.getAttribute('aria-controls')!.split(' ').length).toBe(3);
    expect($$(el, 'tbody[data-fold]').every((b) => (b as HTMLElement).hidden)).toBe(true);

    await userEvent.click(toggle);
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect($$(el, 'tbody[data-fold]').every((b) => !(b as HTMLElement).hidden)).toBe(true);
    expect(text($$(el, 'tbody[data-fold]')[0])).toContain(placeholder); // never a value
    await a11y(el); // open, with its button and its rows
    await userEvent.click(toggle);
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect($$(el, 'tbody[data-fold]').every((b) => (b as HTMLElement).hidden)).toBe(true);
  });

  it('says one row in the singular, and one line for each entity type', async () => {
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [
      wireChange({ changes: [title, stamped('2'), stamped('7', 'Contact'), stamped('8', 'Contact')] } as never),
    ]);
    await until(() => $(el, '[part=diff]'));
    expect($$(el, '[part=stamped-toggle]').map(text)).toEqual([
      '1 more Ledger record only gets its last-edited time or person updated',
      '2 more Contact records only get their last-edited time or person updated',
    ]);
  });

  it('folds the rows of a technical entity the same way, with a count line of their own, and a row that is both is one technical row', async () => {
    const gate = (key: string) => ({ entity: 'Gate', entityLabel: 'Gate', key, kind: 'Modified', isTechnical: true, fields: [{ field: 'Count', before: '1', after: '2' }] });
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [
      wireChange({ changes: [title, gate('1'), gate('2'), stamped('3'), { ...stamped('4'), isTechnical: true }] } as never),
    ]);
    await until(() => $(el, '[part=diff]'));
    expect($$(el, '[part=stamped-toggle]').map(text)).toEqual([
      '2 more Gate records are kept by the system (counters or markers)',
      '1 more Ledger record only gets its last-edited time or person updated',
      '1 more Ledger record is kept by the system (a counter or marker)',
    ]);
    expect($$(el, '[part=diff] tbody.rec').filter((b) => !(b as HTMLElement).hidden).length).toBe(1);
    await a11y(el);
  });

  it('folds a technical field of a row by default, under a count line, and an approver can open it', async () => {
    const row = { entity: 'Note', entityLabel: 'Note', key: '1', kind: 'Added', fields: [{ field: 'Text', before: null, after: 'hi' }, { field: 'Epoch', before: null, after: '1', isTechnical: true }, { field: 'Revision', before: null, after: '1', isTechnical: true }] };
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [wireChange({ changes: [row] } as never)]);
    await until(() => $(el, '[part=diff]'));
    const toggle = $(el, '[part=tech-toggle]') as HTMLButtonElement;
    expect(text(toggle)).toBe('2 technical fields');
    expect($$(el, 'tr[data-tech]').every((r) => (r as HTMLElement).hidden)).toBe(true);
    await userEvent.click(toggle);
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect($$(el, 'tr[data-tech]').every((r) => !(r as HTMLElement).hidden)).toBe(true);
    await a11y(el);
  });
});
