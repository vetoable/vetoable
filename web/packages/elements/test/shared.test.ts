// The shared pieces of the visual spec (§2-3): stage icons, empty states, time, call chips and lookup chips.
import { afterEach, describe, expect, it } from 'vitest';
import { render } from 'lit';
import { userEvent } from 'vitest/browser';
import { ago, callArg, emptyState, lookupChip, outcomeOf, stageIcon, stageOf, time } from '../src/shared.js';
import { msg } from '../src/messages.js';

const w = { t: (k: never, p?: never) => msg('en', k, p), locale: 'en', currency: null } as Parameters<typeof outcomeOf>[0];

afterEach(() => {
  document.body.replaceChildren();
});

function draw(t: unknown): HTMLElement {
  const box = document.createElement('div');
  document.body.append(box);
  render(t, box);
  return box;
}

describe('shared pieces', () => {
  it('stage icons: decoration in the three sizes, and the stage of each status', () => {
    const box = draw([stageIcon('review', 'line'), stageIcon('apply', 'head'), stageIcon('undo', 'pill')]);
    const svgs = [...box.querySelectorAll('svg')];
    expect(svgs.map((s) => [s.getAttribute('width'), s.getAttribute('height'), s.getAttribute('aria-hidden')])).toEqual([
      ['30', '20', 'true'],
      ['22', '15', 'true'],
      ['16', '11', 'true'],
    ]);
    expect(['waiting', 'applied', 'taken-back', 'rejected'].map(stageOf)).toEqual(['review', 'apply', 'undo', null]);
  });

  it('an empty state: the art, a heading and one line', () => {
    const box = draw(emptyState('inbox', 'Nothing is waiting for you', 'All caught up'));
    expect(box.querySelector('svg')!.getAttribute('width')).toBe('216');
    expect([...box.querySelectorAll('p')].map((p) => p.textContent)).toEqual(['Nothing is waiting for you', 'All caught up']);
    expect(draw(emptyState('run', 'x', null, true)).querySelector('svg')!.getAttribute('width')).toBe('150');
  });

  it('time: absolute, or relative in lists; nothing for nothing', () => {
    const now = Date.parse('2026-12-09T10:00:00Z');
    expect([30e3, 120e3, 3 * 3600e3, 2 * 86400e3].map((d) => ago(now - d, now))).toEqual(['now', '2m', '3h', '2d']);
    const box = draw(time('2026-12-09T09:58:00Z', true, now));
    expect(box.querySelector('time')!.textContent).toBe('2m');
    expect(box.querySelector('time')!.getAttribute('datetime')).toBe('2026-12-09T09:58:00Z');
    expect(draw(time(null)).querySelector('time')).toBeNull();
  });

  it('a call chip argument: the values in order; a tool answer in a few words', () => {
    expect(callArg('{"entity":"Order","key":"10249"}')).toBe('Order 10249');
    expect(callArg(null)).toBeNull();
    expect(outcomeOf(w, '{"a":1,"b":2,"c":3}')).toBe('3 fields');
    expect(outcomeOf(w, '[1]')).toBe('1 row');
    expect(outcomeOf(w, 'not json')).toBeNull();
  });

  it('a lookup chip opens to what was sent and what came back, readable, with the exact bytes one fold further', async () => {
    const box = draw(lookupChip(w, { tool: 'get', args: '{"entity":"Order","key":"10249"}', result: '{"order":10249,"total":612.30,"note":null}', ok: true, outcome: '3 fields' }));
    const chip = box.querySelector('details.chip') as HTMLDetailsElement;
    expect(chip.open).toBe(false);
    expect(chip.querySelector('summary')!.textContent!.replace(/\s+/g, ' ').trim()).toBe('get Order 10249 → 3 fields ✓');
    await userEvent.click(chip.querySelector('summary')!);
    expect(chip.open).toBe(true);
    const raws = [...chip.querySelectorAll('[part=raw]')].map((p) => p.textContent);
    expect(raws[1]).toBe('{\n  "order": 10249,\n  "total": 612.30\n}');
    expect([...chip.querySelectorAll('[part=raw-exact]')].map((p) => p.textContent)).toContain('{"order":10249,"total":612.30,"note":null}');
  });
});
