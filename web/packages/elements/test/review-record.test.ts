// <vetoable-review-record> (ADR 0024 step 1): a table per action, a bar from 10 decided and a count below, the window, the
// reasons under a row, and the console section only for the people the server says may see it.
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableReviewRecord } from '../src/review/vetoable-review-record.js';
import type { VetoableConsole } from '../src/console/vetoable-console.js';
import { sectionsFor } from '../src/console/vetoable-console.js';
import { $, $$, a11y, json, mount, problem, text, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';
import { review, reviewRow } from '../../client/test/review-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
  history.replaceState(null, '', location.pathname + location.search);
  asked.length = 0;
});

const asked: URL[] = [];
const server = (answer: (u: URL) => Response, m: unknown = meta({ features: { changes: true, reviewRecord: true }, can: { viewReviewRecord: true } })) =>
  (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/meta') return json(m);
      if (u.pathname === '/vetoable/review-record') {
        asked.push(u);
        return answer(u);
      }
      return inner(i, init);
    }) as typeof fetch;

const open = (answer: (u: URL) => Response, attrs = '', width?: number) =>
  mount<VetoableReviewRecord>(`<vetoable-review-record ${attrs}></vetoable-review-record>`, [], { wrap: server(answer), width });

describe('<vetoable-review-record>', () => {
  it('a row per action: decided, right first time as a bar, taken back, redone by a person', async () => {
    const { el } = await open(() => json(review()));
    await until(() => $(el, '[part=row]'));
    expect(text($(el, '[role=heading]'))).toBe('How the assistant is doing');
    expect($$(el, 'thead th').map(text)).toEqual(['Action', 'Decided', 'Right first time', 'Taken back', 'Redone by a person', 'Reasons']);
    const row = $(el, '[part=row]')!;
    expect(text(row.querySelector('th'))).toContain('Place an order on hold');
    expect(text(row.querySelector('[part=decided]'))).toBe('12 2 waiting');
    expect(text(row.querySelector('[part=bar]'))).toBe('75%'); // 9 applied of 12 decided
    expect(Number((row.querySelector('progress') as HTMLProgressElement).value)).toBe(75);
    expect(text(row.querySelector('[part=taken-back]'))).toBe('1');
    expect(text(row.querySelector('[part=redone]'))).toBe('1');
    expect(text($(el, '.who'))).toBe(''); // one assistant: its name is not repeated on every row
    expect(await a11y(el)).toEqual([]);
  });

  it('under 10 decided: the count, not a percentage and no bar; nothing decided: said so', async () => {
    const few = reviewRow({ decided: 7, applied: 4, rightFirstTime: 4 / 7, waiting: 0 });
    const none = reviewRow({ action: 'prices.cut', actionLabel: 'Cut a price', decided: 0, applied: 0, rejected: 0, takenBack: 0, redone: 0, rightFirstTime: null, reasons: [], waiting: 3 });
    const { el } = await open(() => json(review([few, none])));
    await until(() => $$(el, '[part=row]').length === 2);
    const [a, b] = $$(el, '[part=row]');
    expect(text(a!.querySelector('[part=count]'))).toBe('4 of 7');
    expect(a!.querySelector('progress')).toBeNull();
    expect(a!.textContent).not.toContain('%');
    expect(text(b!.querySelector('[part=count]'))).toBe('Nothing decided yet');
    expect(b!.querySelector('progress')).toBeNull();
  });

  it('names the assistant on each row when more than one made suggestions', async () => {
    const { el } = await open(() => json(review([reviewRow(), reviewRow({ agent: 'agent:pricing', agentName: 'Pricing Assistant', action: 'prices.cut', actionLabel: 'Cut a price' })])));
    await until(() => $$(el, '[part=row]').length === 2);
    expect($$(el, '.who').map(text)).toEqual(['Northwind Assistant', 'Pricing Assistant']);
  });

  it('the window: 30 days at first, 7 or 90 on request, each asking the server for that time', async () => {
    const { el } = await open(() => json(review()));
    await until(() => asked.length === 1 && $(el, '[part=row]'));
    const days = (u: URL) => Math.round((Date.parse(u.searchParams.get('to')!) - Date.parse(u.searchParams.get('from')!)) / 86_400_000);
    expect(days(asked[0]!)).toBe(30);
    expect(text($(el, 'select option:checked'))).toBe('Last 30 days');
    expect($$(el, 'option').map(text)).toEqual(['Last 7 days', 'Last 30 days', 'Last 90 days']);
    await userEvent.selectOptions($(el, 'select')!, '7');
    await until(() => asked.length === 2);
    expect(days(asked[1]!)).toBe(7);
    el.days = 90;
    await until(() => asked.length === 3);
    expect(days(asked[2]!)).toBe(90);
    const { el: seven } = await open(() => json(review()), 'days="7"');
    await until(() => asked.length === 4);
    expect(days(asked[3]!)).toBe(7);
    expect(seven.days).toBe(7);
  });

  it('the reasons are closed until asked for, newest first as the server sent them, who and when above the words', async () => {
    const { el } = await open(() => json(review()));
    await until(() => $(el, '[part=reasons-toggle]'));
    const toggle = $(el, '[part=reasons-toggle]')!;
    expect(text(toggle)).toBe('Why people said no (2)');
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect($(el, '[part=reasons]')).toBeNull();
    expect(toggle.closest('td')).not.toBeNull(); // in a cell of its own, not in the row's heading
    await userEvent.click(toggle);
    await until(() => $(el, '[part=reasons]'));
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    const items = $$(el, '[part=reason]');
    expect(items.map((i) => text(i.querySelector('.why')))).toEqual(['Too early, the customer paid today', 'Not this customer']);
    expect(text(items[0]!.querySelector('.what'))).toMatch(/^Priya · .* — Hold · Order 10249$/);
    expect(await a11y(el)).toEqual([]);
    await userEvent.click(toggle);
    await until(() => $(el, '[part=reasons]') === null);
  });

  it('rejections whose reasons the viewer may not see: no list, said once; more than shown: says so', async () => {
    const hidden = reviewRow({ reasons: [] });
    const more = reviewRow({ action: 'prices.cut', actionLabel: 'Cut a price', moreReasons: true });
    const { el } = await open(() => json(review([hidden, more])));
    await until(() => $$(el, '[part=row]').length === 2);
    expect(text($(el, '[part=reasons-none]'))).toBe('No reasons to show');
    await userEvent.click($(el, '[part=reasons-toggle]')!);
    await until(() => $(el, '[part=reasons]'));
    expect(text($(el, '[part=reasons]'))).toContain('Showing the 20 newest.');
  });

  it('a reason that is blank (all masked or empty) reads "No reason given", never an empty line', async () => {
    const blank = reviewRow({ reasons: [{ changeSetId: '55555555-5555-4555-8555-555555555555', atUtc: '2026-12-12T10:00:00Z', reason: '', by: 'Priya', title: 'Hold · Order 1' }] });
    const { el } = await open(() => json(review([blank])));
    await until(() => $(el, '[part=reasons-toggle]'));
    await userEvent.click($(el, '[part=reasons-toggle]')!);
    await until(() => $(el, '[part=reason]'));
    expect(text($(el, '[part=reason] .why'))).toBe('No reason given');
  });

  it('no suggestions in the window: one sentence, and the selector stays', async () => {
    const { el } = await open(() => json(review([])));
    await until(() => $(el, '[part=empty]'));
    expect(text($(el, '[part=empty]'))).toBe('The assistant has made no suggestions in this time.');
    expect($(el, 'select')).not.toBeNull();
  });

  it('a person who may not see it reads "only for staff", never a status code', async () => {
    const { el } = await open(() => problem(403, 'forbidden'));
    await until(() => $(el, '.alert'));
    expect(text($(el, '.alert'))).toBe('This is only available to staff.');
  });

  it('says suggestion, rejected, taken back - no words from version control', async () => {
    const { el } = await open(() => json(review()));
    await until(() => $(el, '[part=reasons-toggle]'));
    await userEvent.click($(el, '[part=reasons-toggle]')!);
    expect(text($(el, '.review'))).not.toMatch(/\b(change ?sets?|revert|commit|merge|branch|pull request|diff)\b/i);
  });
});

describe('the console section', () => {
  const ALL = { changes: true, records: true, audit: true, agentRuns: true, agents: true, chat: true, reviewRecord: true, events: false };
  const can = (c: Record<string, boolean>) => meta({ features: ALL, can: { readAudit: false, viewAgentRuns: false, administer: false, viewReviewRecord: false, ...c } });

  it('is listed only with the right and the feature, between Assistant activity and the log', () => {
    expect(sectionsFor(can({ viewReviewRecord: true }) as never, false)).toEqual(['inbox', 'assistant', 'history', 'admin-review']);
    expect(sectionsFor(can({}) as never, false)).toEqual(['inbox', 'assistant', 'history']);
    expect(sectionsFor(meta({ features: { ...ALL, reviewRecord: false }, can: { viewReviewRecord: true } }) as never, false)).toEqual(['inbox', 'assistant', 'history']);
    expect(sectionsFor(can({ viewAgentRuns: true, viewReviewRecord: true, readAudit: true }) as never, false)).toEqual(
      ['inbox', 'assistant', 'history', 'admin-activity', 'admin-review', 'admin-log']);
  });

  it('shows "How the assistant is doing" under Admin and opens it on #/admin/review', async () => {
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [wireChange()], { wrap: server(() => json(review()), can({ viewReviewRecord: true })) });
    await until(() => $$(el, 'nav a').length === 4);
    expect($$(el, 'nav a').map(text)).toEqual(['Inbox', 'Assistant', 'History', 'How the assistant is doing']);
    expect(text($(el, '[part=admin]'))).toBe('Admin');
    location.hash = '#/admin/review';
    await until(() => $(el, 'main vetoable-review-record'));
    const window = $(el, 'main vetoable-review-record') as VetoableReviewRecord;
    await until(() => window.shadowRoot?.querySelector('[part=row]'));
    expect(text(window.shadowRoot!.querySelector('[part=row] th'))).toContain('Place an order on hold');
  });

  it('is not drawn for a person without the right', async () => {
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [wireChange()], { wrap: server(() => json(review()), can({})) });
    await until(() => $$(el, 'nav a').length === 3);
    expect($(el, '[part=admin]')).toBeNull();
  });
});
