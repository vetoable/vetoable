import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, ID, mount, text, until, wireChange, type WireChange } from './helpers.js';

// ADR 0020 §4: a pending twin (the same author, the same diff) shows as an amber line on the card and the compact card,
// in the server's words, its link words opening the oldest twin.
const TWIN = '22222222-2222-4222-8222-222222222222';
const LINE = 'The same change is already waiting for a decision — card from 7 Dec. Approving both applies it twice.';
const twin = (over: Partial<WireChange> = {}) =>
  wireChange({
    samePending: [{ id: TWIN, createdAtUtc: '2026-12-07T09:00:00Z' }, { id: '33333333-3333-4333-8333-333333333333', createdAtUtc: '2026-12-09T09:00:00Z' }],
    samePendingText: { code: 'same-pending', params: { count: '1', date: '7 Dec', link: 'card from 7 Dec' }, text: LINE },
    ...over,
  });
const card = (c: WireChange, attrs = '', theme = '') =>
  mount<VetoableChange>(`<vetoable-change change-id="${ID}" ${attrs} ${theme ? `theme="${theme}"` : ''}></vetoable-change>`, [c]);

afterEach(() => document.body.replaceChildren());

/** WCAG contrast of two computed colours (rgb or rgba, opaque enough to read). */
function contrast(a: string, b: string): number {
  const lum = (c: string) => {
    const [r, g, bl] = c.match(/[\d.]+/g)!.slice(0, 3).map(Number).map((v) => {
      const x = v / 255;
      return x <= 0.03928 ? x / 12.92 : ((x + 0.055) / 1.055) ** 2.4;
    }) as [number, number, number];
    return 0.2126 * r + 0.7152 * g + 0.0722 * bl;
  };
  const [hi, lo] = [lum(a), lum(b)].sort((x, y) => y - x) as [number, number];
  return (hi + 0.05) / (lo + 0.05);
}

describe('<vetoable-change>: the same change already waiting', () => {
  it.each(['', 'compact'])('says so in the server words, amber, and its link opens the oldest twin (card%s)', async (attrs) => {
    const { el } = await card(twin(), attrs);
    await until(() => $(el, '[part=same-pending]'));
    const line = $(el, '[part=same-pending]')!;
    expect(text(line)).toBe(LINE);
    expect(line.getAttribute('role')).toBe('note');
    expect(text($(el, '[part=same-pending-link]'))).toBe('card from 7 Dec');
    expect(line.closest('details')).toBeNull(); // in the header: seen without opening the details
    const opened = vi.fn();
    el.addEventListener('vetoable-open', (e) => {
      opened((e as CustomEvent).detail);
      e.preventDefault();
    });
    await userEvent.click($(el, '[part=same-pending-link]')!);
    expect(opened).toHaveBeenCalledWith({ changeId: TWIN });
  });

  it('nothing without a twin, and nothing on a change that no longer waits', async () => {
    const { el } = await card(wireChange());
    await until(() => $(el, '[part=title]'));
    expect($(el, '[part=same-pending]')).toBeNull();
    document.body.replaceChildren();
    const { el: done } = await card(twin({ status: 'Applied' }));
    await until(() => $(done, '[part=title]'));
    expect($(done, '[part=same-pending]')).toBeNull();
  });

  it('a translated line without the link words still links, as a whole', async () => {
    const { el } = await card(twin({ samePendingText: { code: 'other', params: {}, text: 'Déjà en attente.' } }));
    await until(() => $(el, '[part=same-pending]'));
    expect(text($(el, '[part=same-pending-link]'))).toBe('Déjà en attente.');
  });

  it('amber in light and in dark, readable on its own background', async () => {
    const colours: string[][] = [];
    for (const theme of ['light', 'dark']) {
      const { el } = await card(twin(), '', theme);
      await until(() => $(el, '[part=same-pending]'));
      const s = getComputedStyle($(el, '[part=same-pending]')!);
      colours.push([s.color, s.backgroundColor]);
      expect(s.backgroundColor).not.toBe('rgba(0, 0, 0, 0)');
      expect(contrast(s.color, s.backgroundColor)).toBeGreaterThanOrEqual(4.5);
      expect(contrast(getComputedStyle($(el, '[part=same-pending-link]')!).color, s.backgroundColor)).toBeGreaterThanOrEqual(4.5);
      document.body.replaceChildren();
    }
    expect(colours[0]).not.toEqual(colours[1]); // dark has its own amber
  });
});
