import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableAgents } from '../src/agents/vetoable-agents.js';
import { $, $$, a11y, deepText, json, mount, problem, text, until } from './helpers.js';
import { DESCRIBE_MODEL, DESCRIBE_ORDER, agentSees, profiles } from '../../client/test/agents-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

type State = { admin?: boolean; view?: (agent: string, forWhom: string | null) => Response };
const asked: URL[] = [];

function agentsServer(state: State) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/meta')
        return json({ apiVersion: '0.1.0', features: {}, me: { id: 'sam', name: 'Sam Ortiz', kind: 'person', staff: true }, can: { readAudit: false, viewAgentRuns: false, administer: !!state.admin } });
      if (u.pathname === '/vetoable/agents') {
        asked.push(u);
        return state.admin ? json(profiles()) : problem(403, 'forbidden');
      }
      const m = /^\/vetoable\/agents\/([^/]+)\/view$/.exec(u.pathname);
      if (m) {
        asked.push(u);
        const agent = decodeURIComponent(m[1]!);
        return (state.view ?? ((a) => json(agentSees(a === '*' ? { agent: '*', profile: 'default' } : {}))))(agent, u.searchParams.get('for'));
      }
      return inner(i, init);
    }) as typeof fetch;
}

const agents = (state: State = {}, attrs = '', width?: number) =>
  mount<VetoableAgents>(`<vetoable-agents ${attrs}></vetoable-agents>`, [], { wrap: agentsServer(state), width });

describe('<vetoable-agents> for anyone', () => {
  it('what the assistant sees acting for me, in words, then its tools’ own answers byte for byte', async () => {
    asked.length = 0;
    const { el } = await agents();
    await until(() => $(el, '[part=agent-view]'));
    expect($(el, '[part=profiles]')).toBeNull(); // not an administrator
    expect(text($(el, '[part=title]'))).toBe('What Northwind Assistant sees acting for Sam Ortiz');
    expect(asked[0]!.pathname).toBe('/vetoable/agents/agent%3Aassistant/view');
    expect(asked[0]!.searchParams.has('for')).toBe(false);
    const all = text($(el, '[part=agent-view]'));
    expect(all).toContain('Refund refunds.issue approvals decided per suggestion');
    expect(all).toContain('Add a note notes.add needs 1 approval');
    expect(text($(el, '[data-sensitive=yes]'))).toContain('it gets ***');
    expect(text($(el, '[part=not-visible]'))).toContain('Invoice data — Its profile does not include Invoice.');
    expect(text($(el, '[part=not-visible]'))).toContain('Customer.Email field — Sensitive: it gets ***.');
    expect(all).toContain('May ask for: refunds.issue');
    expect(all).toContain('describe_model, describe_entity, query, propose_change');
    // Laid out for reading, every value as sent; the exact bytes one fold below.
    // Each tool answer is a lookup chip (spec §4): describe_model, then describe_entity for each entity.
    const chips = $$(el, '[part=lookup]');
    expect(chips.map((c) => text(c.querySelector('summary')))).toEqual(['describe_model ✓', 'describe_entity Order → 2 fields ✓', 'describe_entity Customer → 1 field ✓']);
    const raws = (i: number) => [...chips[i]!.querySelectorAll('[part=raw]')].map((p) => p.textContent);
    const exact = (i: number) => [...chips[i]!.querySelectorAll('[part=raw-exact]')].map((p) => p.textContent);
    expect(raws(0)).toEqual(['{\n  "entities": [\n    "Order",\n    "Customer"\n  ],\n  "actions": [\n    "refunds.issue"\n  ]\n}']);
    expect(raws(1)[1]).toContain('"description": "Refunded so far, never more than Total"');
    expect(exact(0)).toEqual([DESCRIBE_MODEL]);
    expect(exact(1).at(-1)).toBe(DESCRIBE_ORDER);
  });

  it('a profile that reads everything the person may read; nothing hidden; an unknown kind as it came', async () => {
    const { el } = await agents({
      view: () => json(agentSees({ ceiling: { actions: [], entities: null }, notVisible: [{ name: 'X', kind: 'tool', reason: { code: 'new', params: {}, text: 'New reason.' } }] })),
    });
    await until(() => $(el, '[part=agent-view]'));
    const all = text($(el, '[part=agent-view]'));
    expect(all).toContain('May not ask for anything');
    expect(all).toContain('Reads: every entity the person it acts for may read');
    expect(text($(el, '[part=not-visible]'))).toBe('X tool — New reason.');
    document.body.replaceChildren();
    const { el: none } = await agents({ view: () => json(agentSees({ notVisible: [] })) });
    await until(() => $(none, '[part=agent-view]'));
    expect(text($(none, '[part=agent-view]'))).toContain('Nothing is hidden from it beyond what you see.');
  });

  it('an assistant with no profile: 404; a server error: said', async () => {
    const { el } = await agents({ view: () => problem(404, 'not-found') }, 'agent="agent:nobody"');
    await until(() => $(el, '.alert'));
    expect(text($(el, '.alert'))).toBe('No such assistant, or it has no profile.');
    const { el: bad } = await agents({ view: () => problem(500, 'server') });
    await until(() => $(bad, '.alert'));
    expect(text($(bad, '.alert'))).toMatch(/Something went wrong on the server/);
  });
});

describe('<vetoable-agents>: profiles only for an administrator (P17)', () => {
  it('not an administrator by /meta: never asks for the profiles, so no 403 in the console', async () => {
    asked.length = 0;
    const errors: unknown[] = [];
    document.addEventListener('vetoable-error', (e) => errors.push((e as CustomEvent).detail));
    const { el } = await agents({ admin: false });
    await until(() => $(el, '[part=agent-view]'));
    expect(asked.filter((u) => u.pathname === '/vetoable/agents')).toEqual([]);
    expect($(el, '[part=profiles]')).toBeNull();
    expect(errors).toEqual([]);
  });

  it('an administrator by /meta gets the profiles', async () => {
    asked.length = 0;
    const { el } = await agents({ admin: true });
    await until(() => $$(el, '[part=profile]').length === 2);
    expect(asked.filter((u) => u.pathname === '/vetoable/agents')).toHaveLength(1);
  });
});

describe('<vetoable-agents> for an administrator', () => {
  it('every profile, the first declared one open; the default profile is "*"', async () => {
    asked.length = 0;
    const { el } = await agents({ admin: true });
    await until(() => $$(el, '[part=profile]').length === 2 && $(el, '[part=agent-view]'));
    const [a, d] = $$(el, '[part=profile]');
    expect(text(a)).toMatch(/^Northwind Assistant declared May ask for: refunds\.issue Reads: Order, Customer, Refund, Complaint/);
    expect(text(d)).toMatch(/^Any assistant without its own profile default May not ask for anything Reads: every entity/);
    expect(a!.getAttribute('aria-current')).toBe('true');
    await userEvent.click(d!);
    await until(() => text($(el, '[part=title]')) === 'What an assistant without its own profile sees acting for Sam Ortiz');
    expect(asked.at(-1)!.pathname).toBe('/vetoable/agents/*/view');
  });

  it('acting for someone else: the person goes to the server; refused is said plainly; empty is me', async () => {
    asked.length = 0;
    let refuse = false;
    const { el } = await agents({ admin: true, view: (_, f) => (refuse && f ? problem(403, 'forbidden') : json(agentSees(f ? { actingFor: f, actingForName: 'Priya Raman' } : {}))) });
    await until(() => $(el, '[part=agent-view]'));
    await userEvent.fill($(el, 'input[name=for]')!, 'priya');
    await userEvent.click($(el, '.for button')!);
    await until(() => text($(el, '[part=title]')) === 'What Northwind Assistant sees acting for Priya Raman');
    expect(asked.at(-1)!.searchParams.get('for')).toBe('priya');
    refuse = true;
    await userEvent.fill($(el, 'input[name=for]')!, 'marcus');
    await userEvent.click($(el, '.for button')!);
    await until(() => $(el, '.alert'));
    expect(text($(el, '.alert'))).toBe('Only administrators can see an assistant acting for someone else.');
    await userEvent.fill($(el, 'input[name=for]')!, '');
    await userEvent.click($(el, '.for button')!);
    await until(() => $(el, '[part=agent-view]'));
    expect(asked.at(-1)!.searchParams.has('for')).toBe(false);
  });

  it('for="…" from the page is only sent for an administrator', async () => {
    asked.length = 0;
    const { el } = await agents({}, 'for="priya"');
    await until(() => $(el, '[part=agent-view]'));
    expect(asked.at(-1)!.searchParams.has('for')).toBe(false);
  });
});

describe('<vetoable-agents>: theme and size', () => {
  it.each([
    ['light', 1280],
    ['dark', 360],
  ] as const)('axe, no "{{", nothing sideways (%s, %i px), raw answers unfolded', async (theme, width) => {
    const { el } = await agents({ admin: true }, `theme="${theme}"`, width);
    await until(() => $(el, '[part=agent-view]'));
    $$(el, 'details').forEach((d) => ((d as HTMLDetailsElement).open = true));
    expect(await a11y(el)).toEqual([]);
    expect(deepText(el)).not.toContain('{{');
    const box = $(el, '.agents')!;
    expect(box.scrollWidth).toBeLessThanOrEqual(box.clientWidth + 1);
  });
});
