import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableAgentRun } from '../src/runs/vetoable-agent-run.js';
import type { VetoableAgentRuns } from '../src/runs/vetoable-agent-runs.js';
import { readable, timeline } from '../src/runs/steps.js';
import { $, $$, ID, a11y, deepText, json, mount, problem, text, until, wireChange } from './helpers.js';
import { RAW_RESULT, RUN, agentRun, runSteps, runSummary, step } from '../../client/test/runs-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

type State = { runs?: (q: URLSearchParams) => Response; run?: (id: string, q: URLSearchParams) => Response };
const seen: URL[] = [];

function runsServer(state: State) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/agents/runs') {
        seen.push(u);
        return (state.runs ?? (() => json({ items: [runSummary(), runSummary({ id: 'trigger:9', actingFor: null, actingForName: null, kind: 'trigger', proposed: [], lastStep: 'Nothing to do' })], next: null })))(u.searchParams);
      }
      if (u.pathname.startsWith('/vetoable/agents/runs/')) {
        seen.push(u);
        return (state.run ?? (() => json(agentRun())))(decodeURIComponent(u.pathname.split('/').pop()!), u.searchParams);
      }
      return inner(i, init);
    }) as typeof fetch;
}

const runEl = (state: State = {}, changes = [wireChange()], attrs = '', width?: number) =>
  mount<VetoableAgentRun>(`<vetoable-agent-run run-id="${RUN}" ${attrs}></vetoable-agent-run>`, changes, { wrap: runsServer(state), width });

// Rehearsal 14.12: a refused call showed "query Product ✓" and then "Refused: Unknown entity 'Product'".
const refusedRun = () => [
  step(0, 'message', { role: 'user', text: 'Raise the price of the GPS watch' }),
  step(1, 'call', { name: 'query', arguments: '{"entity":"Product"}' }),
  step(2, 'refused', { name: 'query', text: "Unknown entity 'Product'", result: '{"error":"Unknown entity \'Product\'"}' }),
  step(3, 'call', { name: 'query', arguments: '{"entity":"CatalogItem"}' }),
  step(4, 'result', { name: 'query', result: '[{"Id":99}]' }),
  step(5, 'message', { role: 'assistant', text: 'Found it.' }),
];

describe('a refused call (timeline, no rendering)', () => {
  it('the refusal is the answer of the call before it: refused, paired, and still its own line', () => {
    const items = timeline(refusedRun() as never);
    expect(items.map((i) => i.kind)).toEqual(['person', 'lookups', 'refused', 'lookups', 'ai']);
    const first = items[1] as Extract<ReturnType<typeof timeline>[number], { kind: 'lookups' }>;
    expect(first.calls.map((c) => [c.call?.name, c.result?.kind, c.refused])).toEqual([['query', 'refused', true]]);
    const second = items[3] as typeof first;
    expect(second.calls.map((c) => [c.call?.name, c.result?.kind, c.refused])).toEqual([['query', 'result', false]]);
  });

  it('a refusal of another tool, or with no call open, refuses no chip', () => {
    const other = timeline([step(0, 'call', { name: 'get', arguments: '{}' }), step(1, 'refused', { name: 'query', text: 'no' })] as never);
    expect((other[0] as { calls: { refused: boolean }[] }).calls[0]!.refused).toBe(false);
    const none = timeline([step(0, 'refused', { name: 'query', text: 'no' })] as never);
    expect(none.map((i) => i.kind)).toEqual(['refused']);
  });
});

describe('<vetoable-agent-run>', () => {
  it('every step as people read it, in order: a timeline where the tool calls are one group of lookups', async () => {
    const { el } = await runEl();
    await until(() => $$(el, '[part~=step]').length === 6);
    expect(text($(el, '[part=title]'))).toBe('Northwind Assistant for Sam Ortiz');
    expect(text($(el, '.eyebrow'))).toBe('a conversation');
    const steps = $$(el, '[part~=step]');
    expect(steps.map((s) => s.dataset.kind)).toEqual(['message', 'lookups', 'proposed', 'refused', 'notice', 'message']);
    expect(text(steps[0])).toMatch(/^SO Sam Ortiz .* Sam Ortiz wrote: The napkins never arrived/);
    expect(text(steps[1])).toMatch(/^2 lookups /);
    expect(text(steps[2])).toMatch(/^Made a suggestion .* Refund \$49\.90 · Order 10249/);
    expect(text(steps[3])).toMatch(/^✕ Refused: refunds\.issue: an agent may not approve its own change\./);
    expect(text(steps[4])).toMatch(/^Waiting for approval\./);
    expect(text(steps[5])).toMatch(/^✦ Northwind Assistant AI .* I asked for a refund/);
  });

  it('a refused call shows its chip refused (✕), not answered, and the line says why', async () => {
    const { el } = await runEl({ run: () => json(agentRun(null, refusedRun())) });
    await until(() => $$(el, '[part=lookup]').length === 2);
    const chips = $$(el, '[part=lookup]');
    expect(chips.map((c) => text(c.querySelector('summary')))).toEqual(['query Product ✕', 'query CatalogItem → 1 row ✓']);
    expect(chips[0]!.querySelector('.no')!.getAttribute('aria-label')).toBe('refused');
    expect(chips[0]!.querySelector('.ok')).toBeNull();
    expect(text($(el, '[data-kind=refused] .rule'))).toMatch(/^Refused: Unknown entity 'Product'/);
  });

  it('lookups: each call with its answer is one chip - the tool, its argument, what came back', async () => {
    const { el } = await runEl();
    await until(() => $$(el, '[part=lookup]').length === 2);
    const chips = $$(el, '[part=lookup]');
    expect(chips.map((c) => text(c.querySelector('summary')))).toEqual(['describe_entity Order 10249 → 4 fields ✓', 'propose_change refunds.issue ✓']);
    expect(chips.every((c) => !(c as HTMLDetailsElement).open)).toBe(true);
    expect(getComputedStyle(chips[0]!.querySelector('.fn')!).color).toBe('rgb(21, 23, 26)'); // the accent: the host's ink without --vt-accent
    // A result the assistant got cut says so, under what it got.
    expect(text(chips[0]!.querySelector('[part=full-stored]'))).toBe('Too long, so the assistant got only this part. The full result is stored.');
  });

  it('a result the assistant got whole says nothing about storage', async () => {
    const whole = runSteps().map((s) => (s.index === 2 ? { ...s, fullResultStored: false } : s));
    const { el } = await runEl({ run: () => json(agentRun(null, whole)) });
    await until(() => $$(el, '[part=lookup]').length === 2);
    expect($$(el, '[part=full-stored]')).toHaveLength(0);
  });

  it('what the assistant got back is shown byte for byte; what it sent is indented for reading', async () => {
    const { el } = await runEl();
    await until(() => $(el, '[part=lookup]'));
    const first = $(el, '[part=lookup]')!;
    const raws = [...first.querySelectorAll('[part=raw]')].map((p) => p.textContent);
    const exact = [...first.querySelectorAll('[part=raw-exact]')].map((p) => p.textContent);
    // What it sent, then what it got back: readable, the exact bytes one fold below (P12).
    expect(raws).toEqual([readable('{"entity":"Order","key":"10249"}'), readable(RAW_RESULT)]);
    expect(raws[1]).toContain('"total": 612.30');
    expect(exact).toEqual(['{"entity":"Order","key":"10249"}', RAW_RESULT]);
    expect(readable('not json')).toBe('not json');
    expect(readable(null)).toBe('');
  });

  it('the change it asked for: read with my rights, opens its card, stays current', async () => {
    const { el, server, client } = await runEl();
    await until(() => $(el, '[part=run-change]'));
    expect(text($(el, '[part=run-change]'))).toBe('Refund $49.90 · Order 10249');
    expect(text($(el, '[data-kind=proposed] [part=status]'))).toBe('Waiting for you');
    const opened = vi.fn();
    el.addEventListener('vetoable-open', (e) => opened((e as CustomEvent).detail));
    await userEvent.click($(el, '[part=run-change]')!);
    expect(opened).toHaveBeenCalledWith({ changeId: ID });
    server.set(wireChange({ status: 'Applied', version: 3, canApprove: false }));
    await client.refreshAll();
    await until(() => text($(el, '[data-kind=proposed] [part=status]')) === 'Applied');
  });

  it('a change I may not see says so; a run that is not mine says so', async () => {
    const { el } = await runEl({}, []);
    await until(() => text($(el, '[data-kind=proposed] .change-line')) === 'a suggestion you may not see');
    const { el: gone } = await runEl({ run: () => problem(404, 'not-found') });
    await until(() => text($(gone, '.empty')) === 'This run is not yours to see, or it is gone.');
    const { el: bad } = await runEl({ run: () => problem(500, 'server') });
    await until(() => $(bad, '.alert'));
  });

  it('pages of steps', async () => {
    const all = runSteps();
    const { el } = await runEl({ run: (_, q) => json(q.get('cursor') ? agentRun(null, all.slice(4)) : agentRun('p2', all.slice(0, 4))) });
    await until(() => $$(el, '[part~=step]').length === 2);
    await userEvent.click($(el, '.more button')!);
    await until(() => $$(el, '[part~=step]').length === 6);
    expect($(el, '.more')).toBeNull();
    expect(seen.at(-1)!.searchParams.get('cursor')).toBe('p2');
  });

  it('a step kind a later server adds is shown quietly, not dropped', async () => {
    const odd = { ...runSteps()[6]!, kind: 'thinking', text: 'Considering the order.' };
    const { el } = await runEl({ run: () => json(agentRun(null, [odd])) });
    await until(() => $(el, '[data-kind=thinking]'));
    expect(text($(el, '[data-kind=thinking]'))).toMatch(/^Considering the order\./);
  });
});

describe('<vetoable-agent-runs>', () => {
  it('lists the runs and opens the first next to the list', async () => {
    const { el } = await mount<VetoableAgentRuns>('<vetoable-agent-runs></vetoable-agent-runs>', [wireChange()], { wrap: runsServer({}) });
    await until(() => $$(el, '[part=item]').length === 2);
    expect(text($(el, '.list-title'))).toBe('What the assistant did');
    expect(text($(el, '.count'))).toBe('2 runs');
    const [a, b] = $$(el, '[part=item]');
    expect(text(a)).toMatch(/^✦ Northwind Assistant for Sam Ortiz Proposed a refund of \$86\.40 a conversation 7 steps 1 suggestion made/);
    expect(text(b)).toMatch(/^✦ Northwind Assistant, on its own Nothing to do started by the app/);
    const run = $(el, 'vetoable-agent-run')!;
    await until(() => run.getAttribute('run-id') === RUN && $(run, '[part~=step]'));
  });

  it('choosing fires vetoable-open-run; a host that navigates cancels it', async () => {
    const { el } = await mount<VetoableAgentRuns>('<vetoable-agent-runs></vetoable-agent-runs>', [], { wrap: runsServer({}) });
    await until(() => $$(el, '[part=item]').length === 2);
    const opened = vi.fn();
    el.addEventListener('vetoable-open-run', (e) => opened((e as CustomEvent).detail));
    await userEvent.click($$(el, '[part=item]')[1]!);
    expect(opened).toHaveBeenCalledWith({ runId: 'trigger:9' });
    expect(el.getAttribute('selected')).toBe('trigger:9');
    el.addEventListener('vetoable-open-run', (e) => e.preventDefault());
    await userEvent.click($$(el, '[part=item]')[0]!);
    expect(el.getAttribute('selected')).toBe('trigger:9');
  });

  it('mine, agent and change-set go to the server; empty; error; pages', async () => {
    const { el } = await mount<VetoableAgentRuns>(`<vetoable-agent-runs mine agent="agent:assistant" change-set="${ID}" detail="none"></vetoable-agent-runs>`, [], {
      wrap: runsServer({ runs: (q) => json(q.get('cursor') ? { items: [runSummary({ id: 'r3' })], next: null } : { items: [runSummary()], next: 'c2' }) }),
    });
    await until(() => $$(el, '[part=item]').length === 1);
    expect(text($(el, '.list-title'))).toBe('What the assistant did for you');
    const q = seen.filter((u) => u.pathname === '/vetoable/agents/runs').at(-1)!.searchParams;
    expect([q.get('mine'), q.get('agent'), q.get('changeSet')]).toEqual(['true', 'agent:assistant', ID]);
    expect($(el, 'vetoable-agent-run')).toBeNull();
    await userEvent.click($(el, '.more button')!);
    await until(() => $$(el, '[part=item]').length === 2);
    document.body.replaceChildren();
    const { el: none } = await mount<VetoableAgentRuns>('<vetoable-agent-runs></vetoable-agent-runs>', [], { wrap: runsServer({ runs: () => json({ items: [], next: null }) }) });
    await until(() => text($(none, '.empty:not(.loading)')) === 'The assistant has not done anything here yet.');
    const { el: bad } = await mount<VetoableAgentRuns>('<vetoable-agent-runs></vetoable-agent-runs>', [], { wrap: runsServer({ runs: () => problem(500, 'server') }) });
    await until(() => $(bad, '.alert'));
  });

  it.each([
    ['light', 1280],
    ['dark', 360],
  ] as const)('axe, no "{{", nothing sideways (%s, %i px), steps unfolded', async (theme, width) => {
    const { el } = await mount<VetoableAgentRuns>(`<vetoable-agent-runs theme="${theme}"></vetoable-agent-runs>`, [wireChange()], { wrap: runsServer({}), width });
    const run = () => $(el, 'vetoable-agent-run')!;
    await until(() => run() && $(run(), '[part=run-change]'));
    $$(run(), 'details').forEach((d) => ((d as HTMLDetailsElement).open = true));
    expect(await a11y(el)).toEqual([]);
    expect(deepText(el)).not.toContain('{{');
    for (const box of [$(el, '.wrap')!, $(run(), '.run')!]) expect(box.scrollWidth).toBeLessThanOrEqual(box.clientWidth + 1);
  });
});

describe('narrow run panels', () => {
  it.each([280, 360, 430, 800, 1280])('keeps row text readable at %i px', async (width) => {
    const { el } = await mount<VetoableAgentRuns>('<vetoable-agent-runs></vetoable-agent-runs>', [wireChange()], {
      wrap: runsServer({}), width,
    });
    await until(() => $(el, 'vetoable-agent-run'));
    const list = $(el, '.list')!.getBoundingClientRect();
    if (width >= 760) expect(list.right).toBeLessThanOrEqual($(el, 'vetoable-agent-run')!.getBoundingClientRect().left);
    for (const row of $$(el, '.item')) {
      const time = row.querySelector('time')!.getBoundingClientRect();
      for (const block of row.querySelectorAll('.item-title, .item-summary, .item-meta')) {
        const rect = block.getBoundingClientRect();
        expect.soft(rect.width).toBeGreaterThanOrEqual(8 * parseFloat(getComputedStyle(block).fontSize) * 0.5);
        expect.soft(time.top).toBeGreaterThanOrEqual(rect.bottom);
      }
      expect(time.right).toBeLessThanOrEqual(list.right);
    }
  });

  it.each([280, 360, 430])('shortens only the argument preview at %i px', async (width) => {
    const reason = 'The vase arrived broken and the customer asked for a refund.';
    const args = JSON.stringify({ order: 10249, amount: 49.9, reason });
    const steps = runSteps().map((step, i) => i === 1 ? { ...step, name: 'refunds_issue', arguments: args } : step);
    const { el } = await runEl({ run: () => json(agentRun(null, steps)) }, [wireChange()], '', width);
    await until(() => $(el, '.chip .arg'));
    const chip = $(el, '.chip')!;
    const fn = $(el, '.chip .fn')!;
    const arg = $(el, '.chip .arg')!;
    for (const part of [fn, arg]) {
      expect.soft(part.offsetHeight).toBeLessThanOrEqual(Math.ceil(parseFloat(getComputedStyle(part).lineHeight)));
    }
    expect.soft(fn.scrollWidth).toBeLessThanOrEqual(fn.clientWidth);
    expect.soft(arg.clientWidth).toBeGreaterThan(0);
    expect.soft(arg.scrollWidth).toBeGreaterThan(arg.clientWidth);
    expect.soft(getComputedStyle(arg).textOverflow).toBe('ellipsis');
    expect.soft(parseFloat(getComputedStyle(chip).borderRadius)).toBeLessThanOrEqual(18);
    expect(chip.scrollWidth).toBeLessThanOrEqual(chip.clientWidth);
    await userEvent.click(chip.querySelector('summary')!);
    expect(text(chip.querySelector('[part=raw]'))).toContain(reason);
  });
});
