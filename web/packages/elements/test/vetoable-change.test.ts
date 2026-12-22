import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, $$, ID, a11y, json, mount, problem, text, until, wireChange, type WireChange } from './helpers.js';

const card = (c: WireChange[] = [wireChange()], opts: Parameters<typeof mount>[2] = {}, attrs = "") =>
  mount<VetoableChange>(`<vetoable-change change-id="${c[0]?.id ?? ID}" ${attrs}></vetoable-change>`, c, opts);
const actionsOf = (el: Element) => $$(el, '[data-action]').map((b) => b.getAttribute('data-action'));

afterEach(() => {
  document.body.replaceChildren();
});

describe('<vetoable-change>: what it shows', () => {
  it('who asked and through which assistant, why you, the diff, the email after apply, approvals', async () => {
    const { el } = await card();
    await until(() => $(el, '.card[data-status]'));
    expect(text($(el, '[part=title]'))).toBe('Refund $49.90 · Order 10249');
    expect($(el, '[part=title]')!.getAttribute('aria-level')).toBe('2');
    expect(text($(el, '[part=status]'))).toBe('Waiting for you');
    // The assistant by its display name, as the server gives it, no word added (QA pass 6 P10, ADR 0016 §18).
    expect(text($(el, '.meta'))).toContain('Asked by Sam · via ✦ Northwind Assistant');
    expect(text($(el, '.meta'))).not.toMatch(/assistant assistant/);
    expect($(el, '.spark')!.getAttribute('aria-label')).toMatch(/AI assistant/);
    expect($(el, '.asked-reason')).toBeNull(); // no "Reason given" for the change itself (ADR 0016 §19)
    // Where it stands, once, by the buttons - the policy inside it; no "Why you" block (product map §3).
    expect(text($(el, '[part=status-line]'))).toBe('Waiting for you · 1 approval needed'); // no "applies it now" unless the server says so
    expect($(el, '[part=why]')).toBeNull();
    expect(text($(el, '.sub'))).toBe('What will change (as proposed)');
    const rows = $$(el, '[part=diff-row]').map((r) => text(r));
    expect(rows[0]).toBe('Refunded before: 0.00 after: 49.90');
    expect(text($(el, 'tbody.rec:nth-of-type(2) .rowhead'))).toBe('Refund (new)');
    expect(text($(el, '[part=before].none'))).toContain('—');
    expect(text($(el, '[part=effects]'))).toContain('After it’s applied');
    expect($(el, '[part=decisions]')).toBeNull(); // no "Approvals 0 of 1 · none yet" before a decision
    expect($(el, '.nothing-yet')).toBeNull();
    // The status line stands right above the buttons.
    expect($(el, '[part=status-line]')!.nextElementSibling?.matches('[part=actions], .reject-form, .alert')).toBe(true);
    expect(actionsOf(el)).toEqual(['approve']);
    expect(text($(el, '[part=actions]'))).toContain('Reject…');
  });

  it('the server title wins, its key quiet; the policy from why-you is a few words in the status line', async () => {
    const { el } = await card([wireChange({ title: 'Restock · Adventurer GPS Watch · #99', requiredApprovals: 2, whyYou: { code: 'money', params: { required: '2' }, text: 'It moves money, so it needs 2 approvals.' } })]);
    await until(() => $(el, '[part=status-line]'));
    expect(text($(el, '[part=title]'))).toBe('Restock · Adventurer GPS Watch #99');
    expect(text($(el, '[part=title] [part=key]'))).toBe('#99');
    expect(text($(el, '[part=title] .glue'))).toBe('Watch #99'); // the key glued to the last word
    expect(text($(el, '[part=status-line]'))).toBe('Waiting for you · 0 of 2 approvals · it moves money');
    document.body.replaceChildren();
    const { el: plain } = await card([wireChange({ appliesOnApprove: true, whyYou: { code: 'policy', params: {}, text: "The app's approval policy asks for 1 approval." } } as never)]);
    await until(() => $(plain, '[part=status-line]'));
    expect(text($(plain, '[part=status-line]'))).toBe('Waiting for you · 1 approval needed · Approving applies it now');
  });

  it('the diff is grouped by the record\'s name with a quiet #key; a new row keeps its words', async () => {
    const { el } = await card([
      wireChange({
        changes: [
          { entity: 'CatalogItem', key: '99', displayName: 'Adventurer GPS Watch', kind: 'Modified', fields: [{ field: 'Price', before: '199.99', after: '219.00', type: 'money', currency: 'USD' }] },
          { entity: 'Refund', key: '+1', kind: 'Added', fields: [{ field: 'Amount', before: null, after: '5', type: 'money', currency: 'USD' }] },
        ],
      } as never),
    ]);
    await until(() => $$(el, '.rowhead').length === 2);
    expect($$(el, '.rowhead').map(text)).toEqual(['Adventurer GPS Watch #99', 'Refund (new)']);
    expect(text($(el, '.rowhead [part=key]'))).toBe('#99');
  });

  it('compact: one line of the diff always in sight, the status line, the buttons; the rest under one More details', async () => {
    const { el } = await card([wireChange({ runId: 'chat:sam:7f3a', effects: [{ kind: 'email', text: 'Tell ***' }] })], {}, 'compact');
    await until(() => $(el, '[part=diff-line]'));
    expect(text($(el, '[part=diff-line]'))).toBe('Refunded 0.00 → 49.90');
    // One action row under a thin rule: More details ▸ at its right opens the rest under it, never folded twice.
    const toggle = $(el, '[part=actions] [part=more-toggle]')!;
    expect([text(toggle), toggle.getAttribute('aria-expanded')]).toEqual(['More details ▸', 'false']);
    expect($(el, '[part=compact-body]')).toBeNull();
    expect(getComputedStyle($(el, '[part=actions]')!).borderTopStyle).toBe('solid');
    await userEvent.click(toggle);
    await until(() => $(el, '[part=compact-body]'));
    expect($$(el, 'details')).toHaveLength(0);
    expect($(el, '[part=compact-body] [part=run-link]')).not.toBeNull();
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
  });

  it('someone else approves: who, when the server can say (approverNames), else how many more', async () => {
    const { el } = await card([wireChange({ canApprove: false, canWithdraw: true, requiredApprovals: 2 })]);
    await until(() => $(el, '[part=status-line]'));
    expect(text($(el, '[part=status-line]'))).toBe('Waiting for others · 2 more approvals needed');
    document.body.replaceChildren();
    const { el: named } = await card([wireChange({ canApprove: false, approverNames: ['Marcus', 'Nora'] } as never)]);
    await until(() => $(named, '[part=status-line]'));
    expect(text($(named, '[part=status-line]'))).toBe('Waiting for Marcus or Nora · 1 more approval needed');
  });

  it('two approvals, one given: the count in the pill, the decision with its reason, why you (the window\'s words without the server\'s)', async () => {
    const { el } = await card([
      wireChange({ appliesOnApprove: true, whyYou: null as never, requiredApprovals: 2, approvals: 1, decisions: [{ approverId: 'marcus', approverName: 'Marcus', decision: 'Approve', atUtc: '2026-12-09T10:01:00Z', reason: 'ok by me', askedQuestions: 0, selfApprovalInDevelopment: false }] } as never),
    ]);
    await until(() => $(el, '[part=status]'));
    expect(text($(el, '[part=status]'))).toBe('Waiting for you'); // the count in words by the buttons, never "· 1/2"
    expect(text($(el, '.decisions'))).toContain('Marcus approved');
    expect(text($(el, '.why-not'))).toBe('ok by me');
    expect(text($(el, '[part=decisions] .sub'))).toBe('Decision');
    expect(text($(el, '[part=status-line]'))).toBe('Waiting for you · 1 of 2 approvals · Approving applies it now');
  });

  it('out of date: says so, shows "now", and offers Reject first with the reason', async () => {
    const changes = [{ entity: 'Order', key: '10249', kind: 'Modified' as const, fields: [{ field: 'Refunded', before: '0.00', after: '49.90', ref: null, now: '20.00' } as never] }];
    const { el, server } = await card([wireChange({ changes, outOfDate: true })]);
    await until(() => $(el, '[data-out-of-date]'));
    expect(text($(el, '[part=status]'))).toBe('Out of date');
    expect(text($(el, '[data-now]'))).toBe('now 20.00');
    const [first, second] = $$(el, '[data-action]');
    expect(first!.getAttribute('data-action')).toBe('reject');
    expect(first!.getAttribute('part')).toContain('button-primary');
    expect(text(second)).toBe('Approve anyway');
    await userEvent.click(first!);
    await until(() => text($(el, '[part=status]')) === 'Rejected');
    expect(server.fetch.calls.at(-1)!.body).toEqual({ reason: 'Out of date: the data changed since it was proposed.' });
  });

  it.each([
    ['Stale', 'Out of date', 'What would have changed', 'Planned, not sent: nothing was applied', 'nothing was applied'],
    ['Applied', 'Applied', 'What changed', 'Sent after it was applied', 'Changed as approved.'],
    ['Reverted', 'Taken back', 'What changed', 'Sent after it was applied', 'taken back'],
    ['Rejected', 'Rejected', 'What would have changed', 'Planned, not sent', 'Nothing was changed'],
    ['Withdrawn', 'Withdrawn', 'What would have changed', 'Planned, not sent', 'By the person who asked'],
  ] as const)('%s: its words, the diff heading, the email, the explanation, no buttons', async (status, word, heading, effects, explain) => {
    const { el } = await card([wireChange({ status, canApprove: false })]);
    await until(() => $(el, '[part=reason]'));
    expect(text($(el, '[part=status]'))).toBe(word);
    expect(text($(el, '.sub'))).toBe(heading);
    expect(text($(el, '[part=effects]'))).toContain(effects);
    expect(text($(el, '[part=reason]'))).toContain(explain);
    expect($(el, '[part=actions]')).toBeNull();
    expect($(el, '.nothing-yet')).toBeNull();
  });

  it("a planned effect is its kind and the server's text (ADR 0016 §13); a list's effect, whose text is its kind, says it once", async () => {
    const { el } = await card([
      wireChange({ effects: [{ kind: 'email', text: 'Tell ***: refund the new Refund of $5' }, { kind: 'webhook', text: 'webhook' }] }),
    ]);
    await until(() => $(el, '[part=effects]'));
    expect($$(el, '[part=effects] li').map(text)).toEqual(['Tell ***: refund the new Refund of $5', 'webhook']); // the words, no code
    expect($$(el, '[part=more] [part=codes] code').map(text)).toEqual(['email', 'webhook']); // the codes under More details
  });

  it("values use the monospace token; field names the host's font, or --vt-font when the host sets it", async () => {
    const { el, box } = await card();
    await until(() => $(el, '[part=diff-row]'));
    expect(getComputedStyle($(el, '[part=after]')!).fontFamily).toMatch(/mono|Menlo|Consolas/i);
    expect(getComputedStyle($(el, 'th.fld')!).fontFamily).toBe(getComputedStyle(document.body).fontFamily);
    box.style.setProperty('--vt-font', 'Archivo, sans-serif');
    expect(getComputedStyle($(el, 'th.fld')!).fontFamily).toBe('Archivo, sans-serif');
  });

  it('"How the assistant got here" is under More details and opens the steps right there (a host may take it over)', async () => {
    const { el } = await card([wireChange({ runId: 'chat:sam:7f3a' })]);
    await until(() => $(el, '[part=run-link]'));
    expect($(el, '[part=run-link]')!.closest('details.more')).not.toBeNull();
    expect(text($(el, '[part=run-link]'))).toBe('How the assistant got here');
    const opened = vi.fn();
    el.addEventListener('vetoable-open-run', (e) => opened((e as CustomEvent).detail));
    ($(el, 'details.more') as HTMLDetailsElement).open = true;
    await userEvent.click($(el, '[part=run-link]')!);
    expect(opened).toHaveBeenCalledWith({ runId: 'chat:sam:7f3a' });
    await until(() => $(el, 'vetoable-agent-run[run-id="chat:sam:7f3a"]'));
    expect($(el, '[part=run-link]')!.getAttribute('aria-expanded')).toBe('true');
    await userEvent.click($(el, '[part=run-link]')!);
    await until(() => !$(el, 'vetoable-agent-run'));
    document.body.replaceChildren();
    const { el: host } = await card([wireChange({ runId: 'chat:sam:7f3a' })]);
    host.addEventListener('vetoable-open-run', (e) => e.preventDefault()); // the host opens it its own way
    await until(() => $(host, '[part=run-link]'));
    ($(host, 'details.more') as HTMLDetailsElement).open = true;
    await userEvent.click($(host, '[part=run-link]')!);
    expect($(host, 'vetoable-agent-run')).toBeNull();
    document.body.replaceChildren();
    for (const runId of [null, undefined]) {
      const { el: none } = await card([wireChange(runId === undefined ? {} : { runId })]);
      await until(() => $(none, '[part=title]'));
      expect($(none, '[part=run-link]')).toBeNull();
      document.body.replaceChildren();
    }
  });

  it('agentWork: a quiet line in names only, the run link beside it; nothing without it', async () => {
    const work = { startedBy: 'chat', startedAtUtc: '2026-12-09T10:00:00Z', steps: 9, tools: ['get', 'refunds_issue'], entitiesRead: ['Order'], refused: true };
    const { el } = await card([wireChange({ agentWork: work, runId: 'chat:sam:7f3a' } as never)]);
    await until(() => $(el, '[part=agent-work]'));
    expect(text($(el, '[part=agent-work]'))).toBe('From a chat · 9 steps · read Order · used get, refunds_issue · a rule refused something on the way How the assistant got here');
    document.body.replaceChildren();
    const mcp = { startedBy: 'mcp', startedAtUtc: null, steps: null, tools: ['propose_change'], entitiesRead: [], refused: false };
    const { el: viaMcp } = await card([wireChange({ agentWork: mcp, runId: null } as never)]);
    await until(() => $(viaMcp, '[part=agent-work]'));
    expect(text($(viaMcp, '[part=agent-work]'))).toBe('From an assistant · used propose_change'); // its channel is not known: none is claimed
    expect($(viaMcp, '[part=run-link]')).toBeNull();
    document.body.replaceChildren();
    // The eShop trial: an agent principal proposing through the library's own API (no run, no tools): "From an
    // assistant", never "over MCP".
    const api = { startedBy: 'mcp', startedAtUtc: null, steps: null, tools: [], entitiesRead: [], refused: false };
    const { el: viaApi } = await card([wireChange({ agentWork: api, runId: null } as never)]);
    await until(() => $(viaApi, '[part=agent-work]'));
    expect(text($(viaApi, '[part=agent-work]'))).toBe('From an assistant');
    document.body.replaceChildren();
    const { el: none } = await card([wireChange({ agentWork: null, runId: null } as never)]);
    await until(() => $(none, '[part=title]'));
    expect($(none, '[part=agent-work]')).toBeNull();
  });

  it('data the person may not see is said, not shown', async () => {
    const { el } = await card([wireChange({ hasChangesYouCannotSee: true })]);
    await until(() => $(el, '.hidden-note'));
    expect(text($(el, '.hidden-note'))).toMatch(/may not see/);
  });
});

describe('<vetoable-change>: buttons strictly from can* (U1)', () => {
  const flags = ['canApprove', 'canWithdraw', 'canApply', 'canTakeBack'] as const;
  const combos = Array.from({ length: 16 }, (_, i) => Object.fromEntries(flags.map((f, b) => [f, Boolean(i & (1 << b))])) as Record<(typeof flags)[number], boolean>);

  it.each(combos.map((c) => [JSON.stringify(c), c] as const))('%s', async (_, f) => {
    const { el } = await card([wireChange({ ...f, canRevert: f.canTakeBack })]); // Take back: canTakeBack implies the right
    await until(() => $(el, '.card[data-status]'));
    const expected = [...(f.canApprove ? ['approve'] : []), ...(f.canApply ? ['apply'] : []), ...(f.canTakeBack ? ['revert'] : [])];
    expect(actionsOf(el)).toEqual(expected);
    expect(text($(el, '[part=actions]') ?? null).includes('Reject…')).toBe(f.canApprove);
    expect(text($(el, '[part=actions]') ?? null).includes('Withdraw…')).toBe(f.canWithdraw); // asks first (P19)
  });

  it('approve is offered only on a waiting change, even if a flag says otherwise', async () => {
    const { el } = await card([wireChange({ status: 'Approved', canApprove: true })]);
    await until(() => $(el, '.card[data-status]'));
    expect(actionsOf(el)).toEqual([]);
  });

  it('a new answer that takes the right away takes the button away', async () => {
    const { el, server, client } = await card();
    await until(() => actionsOf(el).length === 1);
    server.set(wireChange({ version: 2, canApprove: false }));
    await client.refreshAll();
    await until(() => actionsOf(el).length === 0);
  });
});

describe('<vetoable-change>: deciding', () => {
  it("a person's click approves: busy until the server answers, then only its answer; event; focus stays on the card", async () => {
    let release!: () => void;
    const gate = new Promise<void>((r) => (release = r));
    const { el, server } = await card(undefined, {
      wrap: (inner) => (async (i: RequestInfo | URL, init?: RequestInit) => {
        if (init?.method === 'POST') await gate;
        return inner(i, init);
      }) as typeof fetch,
    });
    const calls = server.fetch.calls;
    const decided = vi.fn();
    el.addEventListener('vetoable-decided', (e) => decided((e as CustomEvent).detail));
    await until(() => $(el, '[data-action=approve]'));
    await userEvent.click($(el, '[data-action=approve]')!);
    await until(() => text($(el, '[data-action=approve]')) === 'Approving…');
    expect(($(el, '[data-action=approve]') as HTMLButtonElement).disabled).toBe(true);
    expect(text($(el, '[part=status]'))).toBe('Waiting for you'); // no optimistic status
    release();
    await until(() => text($(el, '[part=status]')) === 'Approved');
    expect(decided).toHaveBeenCalledWith({ changeId: ID, action: 'approve', status: 'approved', version: 2 });
    expect(calls.filter((c) => c.method === 'POST')).toHaveLength(1);
    expect(calls.find((c) => c.method === 'POST')!.headers.get('If-Match')).toBe('"v1"');
    await until(() => el.shadowRoot!.activeElement?.classList.contains('card'));
    await until(() => text($(el, '[role=status][aria-live]')) === 'Status: Approved.');
  });

  it('a script cannot press Approve: element.click() does nothing and says it needs a click (U10)', async () => {
    const { el, server } = await card();
    await until(() => $(el, '[data-action=approve]'));
    $(el, '[data-action=approve]')!.click();
    await until(() => $(el, '.alert'));
    expect(text($(el, '.alert'))).toBe('That needs a click on the button.');
    expect(server.fetch.calls.filter((c) => c.method === 'POST')).toHaveLength(0);
  });

  it('nothing is written when the card appears: only reads', async () => {
    const { el, server } = await card();
    await until(() => $(el, '[data-action=approve]'));
    expect(server.fetch.calls.every((c) => c.method === 'GET')).toBe(true);
  });

  it('reject with a reason, from the form, by keyboard', async () => {
    const { el, server } = await card();
    await until(() => $(el, '[data-action=approve]'));
    await userEvent.click([...$$(el, '[part=actions] button')].find((b) => text(b) === 'Reject…')!);
    await until(() => el.shadowRoot!.activeElement?.id === 'reason');
    await userEvent.keyboard('Looks like a scam{Enter}');
    await until(() => text($(el, '[part=status]')) === 'Rejected');
    expect(server.fetch.calls.at(-1)!.body).toEqual({ reason: 'Looks like a scam' });
    expect(text($(el, '.decisions'))).toContain('Priya rejected');
    expect(text($(el, '.why-not'))).toBe('Looks like a scam');
  });

  it('a script cannot reject through the form: requestSubmit is marked trusted by the browser, and is not a gesture', async () => {
    const { el, server } = await card();
    await until(() => $(el, '[data-action=approve]'));
    await userEvent.click([...$$(el, '[part=actions] button')].find((b) => text(b) === 'Reject…')!);
    ($(el, 'form') as HTMLFormElement).requestSubmit();
    await new Promise((r) => setTimeout(r, 50));
    expect(server.fetch.calls.filter((c) => c.method === 'POST')).toHaveLength(0);
  });

  it('cancel closes the form; an empty reason is sent as none', async () => {
    const { el, server } = await card();
    await until(() => $(el, '[data-action=approve]'));
    const open = () => userEvent.click([...$$(el, '[part=actions] button')].find((b) => text(b) === 'Reject…')!);
    await open();
    await userEvent.click([...$$(el, 'form button')].find((b) => text(b) === 'Cancel')!);
    expect($(el, 'form')).toBeNull();
    await open();
    await userEvent.click($(el, 'form button[data-action=reject]')!);
    await until(() => text($(el, '[part=status]')) === 'Rejected');
    expect(server.fetch.calls.at(-1)!.body).toEqual({ reason: null });
  });

  it('a self-approval in development is said beside the decision, and nothing is said beside anyone else (ADR 0029)', async () => {
    const at = '2026-12-09T10:02:00Z';
    const decisions = [
      { approverId: 'dana', approverName: 'Dana', decision: 'Approve' as const, atUtc: at, reason: null, askedQuestions: 0, selfApprovalInDevelopment: true },
      { approverId: 'priya', approverName: 'Priya', decision: 'Approve' as const, atUtc: at, reason: null, askedQuestions: 0, selfApprovalInDevelopment: false },
    ];
    const { el } = await card([wireChange({ status: 'Approved', approvals: 2, canApprove: false, decisions })]);
    await until(() => el.shadowRoot!.querySelectorAll('[part=decisions] li').length === 2);
    const [own, other] = [...el.shadowRoot!.querySelectorAll('[part=decisions] li')];
    expect(text(own!)).toMatch(/Dana approved · self-approval in development/);
    expect(text(own!.querySelector('[part=self-approval]'))).toBe('self-approval in development');
    expect(text(other!)).not.toMatch(/self-approval/);
    expect(other!.querySelector('[part=self-approval]')).toBeNull();
  });

  it('412: the change moved on - says so and shows it as it is now (U9)', async () => {
    const { el, server } = await card();
    await until(() => $(el, '[data-action=approve]'));
    server.set(wireChange({ version: 3, status: 'Approved', approvals: 1, canApprove: false, decisions: [{ approverId: 'marcus', approverName: 'Marcus', decision: 'Approve', atUtc: '2026-12-09T10:02:00Z', reason: null, askedQuestions: 0, selfApprovalInDevelopment: false }] }));
    const errors = vi.fn();
    el.addEventListener('vetoable-error', (e) => errors((e as CustomEvent).detail.code));
    await userEvent.click($(el, '[data-action=approve]')!);
    await until(() => $(el, '.alert[data-kind=moved]'));
    expect(text($(el, '.alert'))).toMatch(/moved on while you were looking/);
    expect(text($(el, '[part=status]'))).toBe('Approved');
    expect(text($(el, '.decisions'))).toContain('Marcus approved');
    expect(actionsOf(el)).toEqual([]);
    expect(errors).toHaveBeenCalledWith('version-mismatch');
  });

  it('409 already decided, 403 no longer allowed: says so and re-reads', async () => {
    for (const [status, code, words] of [[409, 'conflict', /already decided/], [403, 'forbidden', /no longer do that/]] as const) {
      let decided = false;
      const { el } = await card(undefined, {
        wrap: (inner) => (async (i: RequestInfo | URL, init?: RequestInit) => {
          if (!String(i).includes('/changesets')) return inner(i, init);
          if (init?.method === 'POST') {
            decided = true;
            return problem(status, code);
          }
          return json(decided ? wireChange({ version: 2, status: 'Approved', canApprove: false }) : wireChange());
        }) as typeof fetch,
      });
      await until(() => $(el, '[data-action=approve]'));
      await userEvent.click($(el, '[data-action=approve]')!);
      await until(() => $(el, '.alert'));
      expect(text($(el, '.alert'))).toMatch(words);
      await until(() => actionsOf(el).length === 0);
      document.body.replaceChildren();
    }
  });

  it('5xx: a plain sentence with the reference for support; the host gets vetoable-error', async () => {
    const { el } = await card(undefined, {
      wrap: () => (async (_: unknown, init?: RequestInit) => (init?.method === 'POST' ? problem(503, 'unavailable') : json(wireChange()))) as typeof fetch,
    });
    await until(() => $(el, '[data-action=approve]'));
    const errors = vi.fn();
    el.addEventListener('vetoable-error', (e) => errors((e as CustomEvent).detail));
    await userEvent.click($(el, '[data-action=approve]')!);
    await until(() => $(el, '.alert'));
    expect(text($(el, '.alert'))).toBe('This is not possible right now. Try again in a moment. Reference: 00-abc-01');
    expect(errors).toHaveBeenCalledWith({ code: 'unavailable', status: 503, traceId: '00-abc-01' });
  });

  it('take back reports the new change in the event', async () => {
    let reverted = false;
    const { el } = await card([], {
      wrap: () => (async (_: unknown, init?: RequestInit) => {
        if (init?.method === 'POST') {
          reverted = true;
          return json(wireChange({ id: 'new-one', revertOf: ID }));
        }
        return json(reverted ? wireChange({ status: 'Reverted', version: 5, canApprove: false }) : wireChange({ status: 'Applied', canApprove: false, canRevert: true, canTakeBack: true, version: 4 }));
      }) as typeof fetch,
    });
    await until(() => $(el, '[data-action=revert]'));
    const decided = vi.fn();
    el.addEventListener('vetoable-decided', (e) => decided((e as CustomEvent).detail));
    await userEvent.click($(el, '[data-action=revert]')!);
    await until(() => decided.mock.calls.length === 1);
    expect(decided.mock.calls[0]![0]).toMatchObject({ changeId: ID, action: 'revert', newChangeId: 'new-one' });
  });
});

describe('<vetoable-change>: when there is nothing to show', () => {
  it('404: no longer available to you', async () => {
    const { el } = await mount<VetoableChange>('<vetoable-change change-id="nope"></vetoable-change>', []);
    await until(() => text($(el, '.empty')) === 'This suggestion is no longer available to you.');
  });

  it('no id; a failed load offers Try again', async () => {
    const { el: none } = await mount<VetoableChange>('<vetoable-change></vetoable-change>', []);
    await none.updateComplete;
    expect(text($(none, '.empty'))).toBe('No suggestion to show.');
    document.body.replaceChildren();
    let fail = true;
    const { el } = await card(undefined, {
      wrap: (inner) => ((i: RequestInfo | URL, init?: RequestInit) => (fail ? Promise.resolve(problem(500, 'server')) : inner(i, init))) as typeof fetch,
    });
    await until(() => $(el, '.alert'));
    expect(text($(el, '.alert'))).toBe('Something went wrong on the server. Try again. Reference: 00-abc-01');
    fail = false;
    await userEvent.click([...$$(el, 'button')].find((b) => text(b) === 'Try again')!);
    await until(() => $(el, '[data-action=approve]'));
  });

  it('offline: a banner and no writes until the connection is back', async () => {
    const { el } = await card();
    await until(() => $(el, '[data-action=approve]'));
    window.dispatchEvent(new Event('offline'));
    await until(() => text($(el, '.banner')).startsWith('You’re offline'));
    expect(($(el, '[data-action=approve]') as HTMLButtonElement).disabled).toBe(true);
    window.dispatchEvent(new Event('online'));
    await until(() => !$(el, '.banner'));
  });
});

describe('<vetoable-change>: theme, parts, phone, accessibility', () => {
  it('every public part is there', async () => {
    const { el } = await card([wireChange({ canWithdraw: true })]);
    await until(() => $(el, '[data-action]'));
    for (const p of ['card', 'title', 'status', 'diff', 'diff-row', 'before', 'after', 'effects', 'actions', 'button', 'button-primary', 'status-line', 'more'])
      expect($(el, `[part~="${p}"]`), p).not.toBeNull();
  });

  it('--vt-* tokens and ::part style it from outside; theme="dark" turns it dark, theme="light" light', async () => {
    const style = document.createElement('style');
    style.textContent = 'vetoable-change { --vt-accent: rgb(1, 2, 3); } vetoable-change::part(title) { text-decoration: underline; }';
    document.head.append(style);
    const { el } = await card();
    await until(() => $(el, '[data-action=approve]'));
    expect(getComputedStyle($(el, '[data-action=approve]')!).backgroundColor).toBe('rgb(1, 2, 3)');
    expect(getComputedStyle($(el, '[part=title]')!).textDecorationLine).toBe('underline');
    el.setAttribute('theme', 'dark');
    await el.updateComplete;
    const dark = getComputedStyle($(el, '.card')!).backgroundColor;
    el.setAttribute('theme', 'light');
    await el.updateComplete;
    expect(getComputedStyle($(el, '.card')!).backgroundColor).toBe('rgb(255, 255, 255)');
    expect(dark).toBe('rgb(25, 27, 30)');
    style.remove();
  });

  it("the accent is the host's: neutral ink without one (magenta only on ✦), its --vt-accent when set; red words only for Reject, amber for out of date", async () => {
    const { el } = await card([wireChange({ outOfDate: true })]);
    await until(() => $(el, '[data-action=approve]'));
    const reject = getComputedStyle($(el, '[data-action=reject]')!);
    // Out of date, Reject leads: red words and a red edge on the surface, never a red block.
    expect([reject.color, reject.backgroundColor, reject.borderTopColor]).toEqual(['rgb(180, 35, 41)', 'rgb(255, 255, 255)', 'rgb(180, 35, 41)']);
    expect(getComputedStyle($(el, '.pill')!).color).toBe('rgb(135, 88, 0)');
    document.body.replaceChildren();
    const { el: fresh, box } = await card();
    await until(() => $(fresh, '[data-action=approve]'));
    const approve = () => getComputedStyle($(fresh, '[data-action=approve]')!);
    // No --vt-accent: Approve is the host's ink on its surface; the AI mark keeps the magenta.
    expect([approve().backgroundColor, approve().color]).toEqual(['rgb(21, 23, 26)', 'rgb(255, 255, 255)']);
    expect(getComputedStyle($(fresh, '.spark')!).color).toBe('rgb(176, 16, 106)');
    fresh.setAttribute('theme', 'dark');
    await fresh.updateComplete;
    expect([approve().backgroundColor, approve().color]).toEqual(['rgb(236, 238, 241)', 'rgb(25, 27, 30)']);
    expect(getComputedStyle($(fresh, '.spark')!).color).toBe('rgb(255, 107, 189)');
    // The host's accent takes Approve and the AI mark.
    fresh.setAttribute('theme', 'light');
    box.style.setProperty('--vt-accent', 'rgb(0, 90, 160)');
    expect(approve().backgroundColor).toBe('rgb(0, 90, 160)');
    expect(getComputedStyle($(fresh, '.spark')!).color).toBe('rgb(0, 90, 160)');
  });

  it('the diff: a changed value is neutral and struck, the new one highlighted; red only for a deleted record (P21)', async () => {
    const { el } = await card([
      wireChange({
        changes: [
          { entity: 'Order', key: '10249', kind: 'Modified', fields: [{ field: 'Refunded', before: '0.00', after: '49.90' }] },
          { entity: 'Note', key: '7', kind: 'Deleted', fields: [{ field: 'Text', before: 'Call back', after: null }] },
        ],
      }),
    ]);
    await until(() => $$(el, '[part=diff-row]').length === 2);
    const [changed, deleted] = $$(el, '[part=diff-row]').map((r) => ({ was: getComputedStyle(r.querySelector('[part=before]')!), is: getComputedStyle(r.querySelector('[part=after]')!) }));
    expect(changed!.was.backgroundColor).toBe('rgba(0, 0, 0, 0)');
    expect(changed!.was.color).toBe('rgb(93, 100, 112)');
    expect(changed!.was.textDecorationLine).toBe('line-through');
    expect([changed!.is.color, changed!.is.backgroundColor]).toEqual(['rgb(11, 122, 80)', 'rgba(0, 0, 0, 0)']); // the new value in --vt-add, no block
    expect(deleted!.was.color).toBe('rgb(180, 35, 41)'); // only a deleted record's values are red
    expect(await a11y(el)).toEqual([]);
  });

  it('at 360 px the diff stacks per record and nothing scrolls sideways', async () => {
    const { el } = await card([wireChange({ title: 'A rather long title of a refund for order 10249 that wraps' })], { width: 360 });
    await until(() => $(el, '[data-action]'));
    expect(getComputedStyle($(el, '.diff thead')!).position).toBe('absolute');
    expect(getComputedStyle($(el, '.diff tr[part=diff-row]')!).display).toBe('flex');
    const c = $(el, '.card')!;
    expect(c.scrollWidth).toBeLessThanOrEqual(c.clientWidth + 1);
    expect($(el, '[data-action=approve]')!.getBoundingClientRect().height).toBeGreaterThanOrEqual(44);
  });

  it.each(['light', 'dark'])('axe finds nothing in the %s theme (waiting, with the reject form open, and decided)', async (theme) => {
    const { el } = await card([wireChange({ requiredApprovals: 2, approvals: 1, decisions: [{ approverId: 'marcus', approverName: 'Marcus', decision: 'Approve', atUtc: '2026-12-09T10:01:00Z', reason: 'fine', askedQuestions: 0, selfApprovalInDevelopment: false }] })]);
    el.setAttribute('theme', theme);
    await until(() => $(el, '[data-action]'));
    expect(await a11y(el)).toEqual([]);
    await userEvent.click([...$$(el, '[part=actions] button')].find((b) => text(b) === 'Reject…')!);
    expect(await a11y(el)).toEqual([]);
    const { el: done } = await card([wireChange({ status: 'Stale', canApprove: false })]);
    done.setAttribute('theme', theme);
    await until(() => $(done, '[part=reason]'));
    expect(await a11y(done)).toEqual([]);
  });

  it('heading-level sets the levels', async () => {
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}" heading-level="3"></vetoable-change>`, [wireChange()]);
    await until(() => $(el, '[part=title]'));
    expect($(el, '[part=title]')!.getAttribute('aria-level')).toBe('3');
    expect($(el, '.sub')!.getAttribute('aria-level')).toBe('4');
  });
});
