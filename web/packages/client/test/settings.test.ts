// getSettings (ADR 0030 step 1): one GET of /settings, the answer normalized for the window, and the fixtures the window's
// tests use are valid answers of the spec.
import { describe, expect, it } from 'vitest';
import spec from '../../../../openapi/vetoable.json';
import { VetoableClient } from '../src/client.js';
import { ApiError } from '../src/http.js';
import { READS } from '../src/gesture.js';
import { normalizeSettings } from '../src/settings.js';
import { fakeFetch, json, problem } from './fixtures.js';
import { check } from './schema.js';
import { settings, settingsGroup, settingsItem } from './settings-fixtures.js';

describe('getSettings', () => {
  it('reads /settings once, without a body or a query, and it is a read (no gesture needed)', async () => {
    const fetch = fakeFetch(() => json(settings()));
    const view = await new VetoableClient({ fetch }).getSettings();
    expect(fetch.calls).toHaveLength(1);
    expect([fetch.calls[0]!.method, fetch.calls[0]!.url.pathname, fetch.calls[0]!.url.search]).toEqual(['GET', '/vetoable/settings', '']);
    expect(READS).toContain('getSettings');
    expect(view.degraded).toBe(true);
    expect(view.attention.map((a) => a.kind)).toEqual(['warning', 'advice', 'note']);
    expect(view.groups.map((g) => g.id)).toEqual(['approvals', 'visibility', 'agents', 'cards', 'guards', 'background', 'console', 'versions']);
    const approvers = view.groups[0]!.items[0]!;
    expect(approvers).toEqual({ id: 'approvals.approvers', label: 'Who may approve', value: 'The people on the list Vetoable:Approvers', source: 'appsettings', protects: true, values: ['marcus', 'nora'], more: 0 });
    expect(view.groups[0]!.sections.map((s) => [s.id, s.title, s.items.length])).toEqual([['action:refunds.issue', 'Refund', 3], ['action:orders.hold', 'Place an order on hold', 1]]);
    expect(view.groups[1]!.items[0]!.more).toBe(5);
  });

  it('403 for someone without the right is an ApiError the window can show', async () => {
    const fetch = fakeFetch(() => problem(403, 'forbidden', { detail: 'Only someone who may view the settings sees them.' }));
    await expect(new VetoableClient({ fetch }).getSettings()).rejects.toBeInstanceOf(ApiError);
  });

  it('what is missing or of another shape becomes empty, never a crash; an unknown source or kind is kept readable', () => {
    expect(normalizeSettings(null)).toEqual({ degraded: false, attention: [], groups: [] });
    const odd = normalizeSettings({
      degraded: 'true',
      attention: [{ kind: 'alarm', text: 'Something new' }, { kind: 'warning', text: '' }, 'nonsense'],
      groups: [{ id: 'future', title: 'A later group', items: [{ id: 'x', label: 'L', value: 7, source: 'database', protects: 'yes', values: 'no', more: -3, editable: true }, 3], sections: 'none' }, null],
    });
    expect(odd.degraded).toBe(true);
    expect(odd.attention).toEqual([{ kind: 'note', text: 'Something new' }]); // a kind this version does not know reads as a note; a blank text is dropped
    expect(odd.groups).toEqual([
      { id: 'future', title: 'A later group', about: '', sections: [], items: [{ id: 'x', label: 'L', value: '7', source: 'database', protects: false, values: null, more: 0 }] },
    ]);
    expect('editable' in odd.groups[0]!.items[0]!).toBe(false); // a later field is ignored, not carried into the page
  });
});

describe('the settings fixtures are valid answers', () => {
  const s = spec.components.schemas;
  it('SettingsView, SettingsGroup and SettingsItem', () => {
    expect(check(spec, s.SettingsView, settings())).toEqual([]);
    expect(check(spec, s.SettingsView, settings({ attention: [], degraded: false }))).toEqual([]);
    expect(check(spec, s.SettingsGroup, settingsGroup())).toEqual([]);
    expect(check(spec, s.SettingsItem, settingsItem({ values: ['a'], more: 2 }))).toEqual([]);
  });

  it('the checker rejects a source the spec does not name and a missing field', () => {
    expect(check(spec, s.SettingsItem, settingsItem({ source: 'database' }))).not.toEqual([]);
    const { protects: _, ...without } = settingsItem();
    expect(check(spec, s.SettingsItem, without)).not.toEqual([]);
    expect(check(spec, s.SettingsView, { ...settings(), groups: [settingsGroup({ id: 'secrets' })] })).not.toEqual([]);
  });
});
