// Review E4-3: the card and the list speak people's words. Server words first; sensible fallbacks without them.
import { describe, expect, it } from 'vitest';
import { normalizeChange, recordKeyParts } from '@vetoable/client';
import { formatValue, recordName, summaryOf, titleOf, type Words } from '../src/change/describe.js';
import { msg } from '../src/messages.js';
import { typedRefund, wireChange } from './helpers.js';

const words = (currency: string | null = null, locale = 'en-US'): Words => ({ t: (k, p) => msg(locale, k, p), locale, currency });
const money = (currency: string | null = 'USD') => ({ type: 'money' as const, currency });

describe('values by type', () => {
  it('money with its own currency, the host currency, or a plain amount', () => {
    expect(formatValue(words(), money(), '86.4')).toBe('$86.40');
    expect(formatValue(words('EUR'), money(null), '86.4')).toBe('€86.40');
    expect(formatValue(words(), money(null), '1234.5')).toBe('1,234.50');
    expect(formatValue(words(), money(), 'n/a')).toBe('n/a');
    expect(formatValue(words(), money('NOT-A-CODE'), '1')).toBe('1');
    expect(formatValue(words(null, 'de-DE'), money('EUR'), '86.4')).toMatch(/86,40\s?€/);
  });

  it('numbers, dates, yes/no; an unknown type as it came; no value as a dash', () => {
    expect(formatValue(words(), { type: 'number', currency: null }, '12000')).toBe('12,000');
    expect(formatValue(words(), { type: 'date', currency: null }, '2026-11-02')).toBe('Nov 2, 2026');
    expect(formatValue(words(), { type: 'datetime', currency: null }, '2026-11-02T14:30:00')).toMatch(/Nov 2, 2026.*2:30/);
    expect(formatValue(words(), { type: 'date', currency: null }, 'soon')).toBe('soon');
    expect(formatValue(words(), { type: 'boolean', currency: null }, 'true')).toBe('yes');
    expect(formatValue(words(), { type: 'boolean', currency: null }, 'False')).toBe('no');
    expect(formatValue(words(), { type: 'boolean', currency: null }, 'maybe')).toBe('maybe');
    expect(formatValue(words(), { type: 'number', currency: null }, 'x')).toBe('x');
    expect(formatValue(words(), { type: null, currency: null }, '86.4')).toBe('86.4');
    expect(formatValue(words(), { type: 'money', currency: 'USD' }, null)).toBe('—');
  });
});

describe('title and summary', () => {
  it('the server title wins; else the action in words, the amount and the record', () => {
    expect(titleOf(words(), normalizeChange(typedRefund({ title: 'Refund $86.40 · order 10249' })), recordKeyParts)).toBe('Refund $86.40 · order 10249');
    expect(titleOf(words(), normalizeChange(typedRefund()), recordKeyParts)).toBe('Refund $86.40 · Order 10249');
    // Without the server's words: the action id and the record, never nothing.
    expect(titleOf(words(), normalizeChange(wireChange({ title: '', actionLabel: '' })), recordKeyParts)).toBe('refunds.issue · Order 10249');
    expect(titleOf(words(), normalizeChange(wireChange({ title: '', actionLabel: '', changes: [] })), recordKeyParts)).toBe('refunds.issue');
  });

  it('a composite key shows its parts, never the escaped string', () => {
    const r = { entity: 'UserRole', key: 'a\\,b,admin', kind: 'modified' as const };
    expect(recordName(words(), r, recordKeyParts)).toBe('User Role a,b · admin'); // no label: the code name in words
    expect(recordName(words(), { ...r, entityLabel: 'User role' }, recordKeyParts)).toBe('User role a,b · admin');
  });

  it('the summary is the server line or nothing - never a value of the diff (rehearsal 14.12)', () => {
    expect(summaryOf(words(), normalizeChange(typedRefund({ summary: 'Napkins, 12 pcs' })))).toBe('Napkins, 12 pcs');
    // The change's reason is how it ended (the system's or a rejecter's), never what tells it apart (ADR 0016 §19).
    expect(summaryOf(words(), normalizeChange(typedRefund({ reason: 'Broken in transit' })))).toBeNull();
    // A new row of the app's own (an event-log row with its CreationTime) is not a line for people.
    const logged = normalizeChange(
      wireChange({
        summary: null,
        changes: [
          {
            entity: 'IntegrationEventLog',
            key: '+1',
            kind: 'Added',
            fields: [{ field: 'CreationTime', before: null, after: '2026-12-14T05:00:23.1418030Z', ref: null, type: null as never }],
          },
          { entity: 'CatalogItem', key: '99', kind: 'Modified', fields: [{ field: 'Price', before: '12', after: '14', ref: null, type: null as never }] },
        ],
      }),
    );
    expect(summaryOf(words(), logged)).toBeNull();
    expect(summaryOf(words(), normalizeChange(wireChange({ summary: null, changes: [] })))).toBeNull();
  });

});
