import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableAudit } from '../src/audit/vetoable-audit.js';
import { dayStart } from '../src/audit/vetoable-audit.js';
import { chooseTarget } from '../src/audit/export-file.js';
import { $, $$, ID, a11y, deepText, json, mount, problem, text, until } from './helpers.js';
import { auditEntry, verifyBroken, verifyOk } from '../../client/test/records-fixtures.js';

type State = { list?: (q: URLSearchParams) => Response; verify?: (q: URLSearchParams) => Response; exportBody?: string; exportStatus?: number };
const calls: URL[] = [];

function auditServer(state: State) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname.startsWith('/vetoable/audit')) calls.push(u);
      if (u.pathname === '/vetoable/audit') return (state.list ?? (() => json({ items: [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved')], next: null })))(u.searchParams);
      if (u.pathname === '/vetoable/audit/verify') return (state.verify ?? (() => json(verifyOk(2))))(u.searchParams);
      if (u.pathname === '/vetoable/audit/export') {
        if (state.exportStatus) return problem(state.exportStatus, 'forbidden');
        const body = state.exportBody ?? [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved'), { verify: verifyOk(2), upToSeq: 2 }].map((x) => JSON.stringify(x) + '\n').join('');
        return new Response(body, { headers: { 'Content-Type': 'application/x-ndjson' } });
      }
      return inner(i, init);
    }) as typeof fetch;
}

const audit = (state: State = {}, attrs = '', width?: number) =>
  mount<VetoableAudit>(`<vetoable-audit ${attrs}></vetoable-audit>`, [], { wrap: auditServer(state), width });

/** A save picker that records what was written, as Chromium's File System Access would. */
function fakePicker(opts: { cancel?: boolean; failWrite?: boolean } = {}) {
  const file = { chunks: [] as Uint8Array[], closed: false, aborted: false, name: '' };
  Object.defineProperty(window, 'showSaveFilePicker', {
    configurable: true,
    value: async (o: { suggestedName: string }) => {
      if (opts.cancel) throw new DOMException('cancelled', 'AbortError');
      file.name = o.suggestedName;
      return {
        createWritable: async () => ({
          write: async (c: Uint8Array) => {
            if (opts.failWrite) throw new DOMException('The disk is full.', 'QuotaExceededError');
            file.chunks.push(c);
          },
          close: async () => void (file.closed = true),
          abort: async () => void (file.aborted = true),
        }),
      };
    },
  });
  return file;
}

beforeEach(() => {
  calls.length = 0;
});
afterEach(() => {
  document.body.replaceChildren();
  Object.defineProperty(window, 'showSaveFilePicker', { configurable: true, value: undefined });
  vi.restoreAllMocks();
});

describe('<vetoable-audit>: search', () => {
  it('opens with the log; each entry says who did what, and opens its change', async () => {
    const { el } = await audit();
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    expect(text($(el, '.count'))).toBe('2 entries');
    expect(text($$(el, '[part=journal-entry]')[0])).toMatch(/Sam Ortiz through Northwind Assistant asked for it entry 1/);
    const opened = vi.fn();
    el.addEventListener('vetoable-open', (e) => opened((e as CustomEvent).detail));
    await userEvent.click($$(el, '[part=journal-change]')[0]!);
    expect(opened).toHaveBeenCalledWith({ changeId: ID });
  });

  it('change-set opens on one change; not an auditor: says what is possible', async () => {
    const { el } = await audit({ list: (q) => (q.get('changeSet') ? json({ items: [auditEntry(1, 'Proposed')], next: null }) : problem(403, 'forbidden')) });
    await until(() => $(el, '.note'));
    expect(text($(el, '.note'))).toMatch(/Only auditors can search the whole log/);
    document.body.replaceChildren();
    const { el: one } = await audit({}, `change-set="${ID}"`);
    await until(() => $$(one, '[part=journal-entry]').length === 2);
    expect(calls.filter((c) => c.pathname === '/vetoable/audit').at(-1)!.searchParams.get('changeSet')).toBe(ID);
    expect(text($(one, '.tools button'))).toBe('Check this suggestion’s log');
  });

  it('the form sends change, record, person and the days as instants (to: the whole day)', async () => {
    const { el } = await audit();
    await until(() => $(el, 'form'));
    const input = (name: string) => $(el, `input[name=${name}]`) as HTMLInputElement;
    await userEvent.fill(input('record'), 'Order:10249');
    await userEvent.fill(input('actor'), 'sam');
    input('from').value = '2026-12-01';
    input('to').value = '2026-12-09';
    await userEvent.click($(el, 'form button[type=submit]')!);
    await until(() => calls.filter((c) => c.pathname === '/vetoable/audit').length === 2);
    const q = calls.filter((c) => c.pathname === '/vetoable/audit')[1]!.searchParams;
    expect(q.get('record')).toBe('Order:10249');
    expect(q.get('actor')).toBe('sam');
    expect(q.get('from')).toBe(dayStart('2026-12-01'));
    expect(q.get('to')).toBe(dayStart('2026-12-10'));
    expect(q.get('changeSet')).toBeNull();
    expect(dayStart('not a day')).toBeUndefined();
  });

  it('pages; nothing found; an error', async () => {
    const { el } = await audit({ list: (q) => json(q.get('cursor') ? { items: [auditEntry(3, 'Applied')], next: null } : { items: [auditEntry(1, 'Proposed')], next: 'c2' }) });
    await until(() => $(el, '.more button'));
    expect(text($(el, '.count'))).toBe('1 entry, more below');
    await userEvent.click($(el, '.more button')!);
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    document.body.replaceChildren();
    const { el: none } = await audit({ list: () => json({ items: [], next: null }) });
    await until(() => text($(none, '.count')) === 'No entries match.');
    const { el: bad } = await audit({ list: () => problem(500, 'server') });
    await until(() => $(bad, '.alert'));
  });
});

describe('<vetoable-audit>: verify', () => {
  it('the whole log: intact, or where it was changed', async () => {
    let broken = false;
    const { el } = await audit({ verify: () => json(broken ? verifyBroken() : verifyOk(2)) });
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    await userEvent.click($(el, '.tools button')!);
    await until(() => $(el, '[part=verify]'));
    expect(text($(el, '[part=verify]'))).toBe('The log is intact: 2 entries checked.');
    expect(calls.find((c) => c.pathname === '/vetoable/audit/verify')!.searchParams.has('changeSet')).toBe(false);
    broken = true;
    await userEvent.click($(el, '.tools button')!);
    await until(() => text($(el, '[part=verify]')).startsWith('The log was tampered with'));
  });

  it('not an auditor: said plainly', async () => {
    const { el } = await audit({ verify: () => problem(403, 'forbidden') });
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    await userEvent.click($(el, '.tools button')!);
    await until(() => $(el, '.alert'));
    expect(text($(el, '.alert'))).toMatch(/Only auditors/);
  });
});

describe('<vetoable-audit>: export', () => {
  const exportButton = (el: Element) => $$(el, '.tools button')[1]!;

  it('streams into the file the person chose; complete and intact', async () => {
    const file = fakePicker();
    const { el } = await audit();
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    await userEvent.click(exportButton(el));
    await until(() => $(el, '[part=export-result]'));
    expect(text($(el, '[part=export-result]'))).toBe('Exported 2 entries up to entry 2. The log checks out.');
    expect($(el, '[part=export-result]')!.dataset.kind).toBe('ok');
    expect(file.closed).toBe(true);
    expect(file.name).toMatch(/^vetoable-audit-.*\.jsonl$/);
    expect(new TextDecoder().decode(new Uint8Array(file.chunks.flatMap((c) => [...c])))).toContain('"verify"');
  });

  it('a log that does not check out is a whole file with a warning; a cut answer is "Export incomplete" and no file', async () => {
    const broken = [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved'), auditEntry(3, 'Applied'), { verify: verifyBroken(), upToSeq: 3 }].map((x) => JSON.stringify(x) + '\n').join('');
    fakePicker();
    const { el } = await audit({ exportBody: broken });
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    await userEvent.click(exportButton(el));
    await until(() => $(el, '[part=export-result]'));
    expect(text($(el, '[part=export-result]'))).toBe('Exported 3 entries up to entry 3, but the log does not check out: the first changed entry is 3.');
    document.body.replaceChildren();

    const file = fakePicker();
    const { el: cut } = await audit({ exportBody: JSON.stringify(auditEntry(1, 'Proposed')) + '\n' + JSON.stringify(auditEntry(2, 'Approved')).slice(0, 20) });
    await until(() => $$(cut, '[part=journal-entry]').length === 2);
    await userEvent.click(exportButton(cut));
    await until(() => $(cut, '[part=export-result]'));
    expect(text($(cut, '[part=export-result]'))).toBe('Export incomplete: the connection dropped in the middle of an entry. Do not rely on this file; export again.');
    expect(file.aborted).toBe(true);
    expect(file.closed).toBe(false);
  });

  it('without a file picker: kept in memory and downloaded only when complete', async () => {
    const clicks: string[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      clicks.push(this.download);
    });
    const { el } = await audit();
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    await userEvent.click(exportButton(el));
    await until(() => $(el, '[part=export-result]'));
    expect(clicks).toHaveLength(1);
    expect(clicks[0]).toMatch(/\.jsonl$/);
    document.body.replaceChildren();
    const { el: missing } = await audit({ exportBody: JSON.stringify(auditEntry(1, 'Proposed')) + '\n' });
    await until(() => $$(missing, '[part=journal-entry]').length === 2);
    await userEvent.click(exportButton(missing));
    await until(() => $(missing, '[part=export-result]'));
    expect(text($(missing, '[part=export-result]'))).toMatch(/^Export incomplete: the answer ended before its final check/);
    expect(clicks).toHaveLength(1);
  });

  it('the file cannot be written: says so, apart from a cut answer, and keeps nothing', async () => {
    const file = fakePicker({ failWrite: true });
    const { el } = await audit();
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    await userEvent.click(exportButton(el));
    await until(() => $(el, '[part=export-result]'));
    expect(text($(el, '[part=export-result]'))).toBe('Couldn’t write the file — check space and permissions, then export again.');
    expect($(el, '[part=export-result]')!.dataset.kind).toBe('bad');
    expect(file.aborted).toBe(true);
    expect(file.closed).toBe(false);
  });

  it('a cancelled picker, or a refused export', async () => {
    fakePicker({ cancel: true });
    const { el } = await audit();
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    await userEvent.click(exportButton(el));
    await until(() => text($(el, '[part=export-result]')) === 'Export cancelled.');
    document.body.replaceChildren();
    fakePicker();
    const { el: no } = await audit({ exportStatus: 403 });
    await until(() => $$(no, '[part=journal-entry]').length === 2);
    await userEvent.click(exportButton(no));
    await until(() => $(no, '[part=export-result]'));
    expect(text($(no, '[part=export-result]'))).toMatch(/Only auditors/);
  });

  it('chooseTarget: the memory target never downloads an incomplete export', async () => {
    const t = (await chooseTarget({} as Window))!;
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    t.finish({ complete: false, gap: 'no-verify-line', entries: 1, verify: null, upToSeq: null, bytes: 1 });
    expect(click).not.toHaveBeenCalled();
  });
});

describe('<vetoable-audit>: theme and size', () => {
  it.each([
    ['light', 1280],
    ['dark', 360],
  ] as const)('axe, no "{{", nothing sideways (%s, %i px)', async (theme, width) => {
    const { el } = await audit({}, `theme="${theme}"`, width);
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    expect(await a11y(el)).toEqual([]);
    expect(deepText(el)).not.toContain('{{');
    const box = $(el, '.audit')!;
    expect(box.scrollWidth).toBeLessThanOrEqual(box.clientWidth + 1);
  });
});
