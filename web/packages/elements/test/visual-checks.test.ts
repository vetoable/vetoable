// The visual spec's checks (§6) over every window: 1 axe AA in light and dark; 2 every text's size is on the scale and
// its family is one of the three voices; 3 red and amber mean one thing each; 4 no stage icon inside a diff table.
// Check 5 is the screenshots (shots.test.ts), check 6 the keys (card-keys, journal-keys, the inbox, shortcut.test).
import { afterEach, describe, expect, it } from 'vitest';
import { a11y, json, mount, until, wireChange, $, $$ } from './helpers.js';
import { agentRun, runSummary } from '../../client/test/runs-fixtures.js';
import { auditEntry, historyPage, summary, verifyBroken } from '../../client/test/records-fixtures.js';
import { agentSees, profiles } from '../../client/test/agents-fixtures.js';
import { conversation, meta, message, part } from '../../client/test/chat-fixtures.js';
import { questionPage, turn } from '../../client/test/questions-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
  document.body.removeAttribute('style');
});

function everything(inner: typeof fetch) {
  return (async (i: RequestInfo | URL, init?: RequestInit) => {
    const p = new URL(String(i), location.href).pathname;
    if (p === '/vetoable/meta') return json(meta({ features: { changes: true, chat: true, ask: true, events: false }, can: { readAudit: true, viewAgentRuns: true, administer: true } }));
    if (p.endsWith('/questions')) return json(questionPage([turn(), turn({ id: 'h', seq: 2, answer: null, answerState: 'hidden-for-you' }), turn({ id: 'f', seq: 3, answer: null, answerState: 'failed' }), turn({ id: 'i', seq: 4, answer: null, answerState: 'interrupted' })]));
    if (p === '/vetoable/agents/runs') return json({ items: [runSummary()], next: null });
    if (p.startsWith('/vetoable/agents/runs/')) return json(agentRun());
    if (p === '/vetoable/agents') return json(profiles());
    if (/^\/vetoable\/agents\/[^/]+\/view$/.test(p)) return json(agentSees());
    if (p.endsWith('/summary')) return json(summary());
    if (p.endsWith('/history')) return json(historyPage());
    if (p === '/vetoable/audit') return json({ items: [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved', { masked: true }), auditEntry(3, 'Applied')], next: null });
    if (p === '/vetoable/audit/verify') return json(verifyBroken());
    if (p === '/vetoable/agents/chat/conversations' && init?.method === 'POST') return json(conversation(), { status: 201 });
    if (p.endsWith('/messages'))
      return json({ items: [message('m1', 'me', [part('text', { text: 'Refund the vase' })]), message('m2', 'assistant', [part('text', { text: 'I asked for it.' }), part('step', { name: 'get', summary: 'Read Order 10249' })])], next: null });
    return inner(i, init);
  }) as typeof fetch;
}

const ID = '3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11';
const changes = [
  wireChange({
    outOfDate: true,
    changes: [
      { entity: 'Order', key: '10249', kind: 'Modified', fields: [{ field: 'Refunded', before: '0.00', after: '15.00', type: 'money', currency: 'USD', now: '20.00' }, { field: 'Email', before: '***', after: '***', type: 'masked' }] },
      { entity: 'Note', key: '7', kind: 'Deleted', fields: [{ field: 'Text', before: 'Call back', after: null }] },
    ],
  }),
  wireChange({ id: 'stale-1', status: 'Stale', canApprove: false }),
  wireChange({ id: 'ask-1', canAsk: true, questionCount: 4 }),
];

const WINDOWS: [string, string, (el: HTMLElement) => unknown, ((el: HTMLElement) => Promise<void>)?][] = [
  ['run', '<vetoable-agent-run run-id="chat:sam:7f3a"></vetoable-agent-run>', (el) => $$(el, '[part~=step]').length > 2],
  ['card', `<vetoable-change change-id="${ID}"></vetoable-change>`, (el) => $(el, '[part=actions]')],
  // The questions thread, open: an answer with its chips, hidden for you (amber), failed, interrupted (ADR 0023).
  [
    'card-questions',
    '<vetoable-change change-id="ask-1"></vetoable-change>',
    (el) => $(el, '[part=questions-toggle]'),
    async (el) => {
      ($(el, '[part=questions-toggle]') as HTMLButtonElement).click(); // opens a fold: a read, no gesture
      await until(() => $$(el, '[part=question]').length === 4);
    },
  ],
  ['card-compact', `<vetoable-change compact change-id="${ID}"></vetoable-change>`, (el) => $(el, '[part=actions]')],
  ['stale', '<vetoable-change change-id="stale-1"></vetoable-change>', (el) => $(el, '[part=reason]')],
  ['inbox', '<vetoable-inbox></vetoable-inbox>', (el) => $(el, 'vetoable-change') && $($(el, 'vetoable-change')!, '[part=actions]')],
  ['runs', '<vetoable-agent-runs detail="none"></vetoable-agent-runs>', (el) => $(el, '[part=item]')],
  ['badge', '<vetoable-record-badge entity="Order" key="10249"></vetoable-record-badge>', (el) => $(el, '[part=badge]')],
  ['history', '<vetoable-record-history entity="Order" key="10249"></vetoable-record-history>', (el) => $$(el, '[part=history-item]').length > 0],
  ['audit', '<vetoable-audit></vetoable-audit>', (el) => $$(el, '[part=journal-entry]').length > 0],
  ['agents', '<vetoable-agents></vetoable-agents>', (el) => $(el, '[part=agent-view]')],
  ['chat', '<vetoable-chat></vetoable-chat>', (el) => $(el, 'textarea')],
  ['bell', '<vetoable-bell></vetoable-bell>', (el) => $(el, '[part=bell]')],
];

async function open(markup: string, ready: (el: HTMLElement) => unknown, theme?: string, host: Host = 'plain', prepare?: (el: HTMLElement) => Promise<void>) {
  document.body.setAttribute('style', HOSTS[host].style);
  const { el } = await mount<HTMLElement>(theme ? markup.replace('>', ` theme="${theme}">`) : markup, changes, { wrap: everything });
  await until(() => ready(el), 4000);
  await prepare?.(el);
  if (el.localName === 'vetoable-audit') {
    ($$(el, '.tools button')[0] as HTMLButtonElement).click(); // a read: the broken log's marks and strip
    await until(() => $(el, '[part=verify]'));
  }
  return el;
}

/** Every element with its own text, through shadow roots (nested windows included). */
function texts(root: Element): Element[] {
  const out: Element[] = [];
  const walk = (n: Node) => {
    if (n instanceof Element) {
      if ([...n.childNodes].some((c) => c.nodeType === Node.TEXT_NODE && c.textContent!.trim())) out.push(n);
      if (n.shadowRoot) walk(n.shadowRoot);
    }
    for (const c of n.childNodes) walk(c);
  };
  walk(root);
  return out.filter((e) => e.localName !== 'style' && e.localName !== 'script' && !e.closest('svg') && getComputedStyle(e).display !== 'none' && !(e as HTMLElement).closest('.vh'));
}

/**
 * The hosts the windows are checked in: a plain page (the system font at 16 px, no brand) - the windows take its font
 * and size - and a branded one that sets the tokens (the sandbox's Archivo and serif at 15 px).
 */
const MONO = 'ui-monospace, "SF Mono", SFMono-Regular, Menlo, monospace';
const HOSTS = {
  plain: { style: 'font: 16px system-ui, sans-serif', families: ['system-ui, sans-serif', MONO] },
  brand: {
    style: 'font: 16px system-ui, sans-serif; --vt-font: Archivo, sans-serif; --vt-font-voice: Georgia, serif; --vt-text-md: 15px; --vt-accent: light-dark(#b0106a, #ff6bbd)',
    families: ['Archivo, sans-serif', 'Georgia, serif', MONO],
  },
} as const;
type Host = keyof typeof HOSTS;
/** The scale as ratios of the window's base size (the host's, or --vt-text-md); phone sizes included. */
const RATIOS = [0.8, 0.9, 1, 1.1667, 1.4667, 1.1333, 1.3333, 1.1, 1.2]; // 1.2: the compact card's title (polish 5)
const RED = new Set(['rgb(180, 35, 41)', 'rgb(255, 125, 125)']);
/** Emerald (graphite palette): a person's decision and the result - approved/applied, ✓, the diff's "after". */
const EMERALD = new Set(['rgb(11, 122, 80)', 'rgb(63, 217, 154)']);
const AMBER = new Set(['rgb(135, 88, 0)', 'rgb(240, 196, 106)']);
const RED_MEANS = '[data-action=reject], .btn.danger, .alert, .failed, .rule, .dot.no, .no, tbody[data-kind=deleted], li[data-state=broken], .verify[data-intact=no], .reason[data-status=rejected], .reason[data-status=failed], .pill[data-status=rejected], .pill[data-status=failed], .outcome[data-kind=bad]';
const EMERALD_MEANS = '.is, .ok, .pill[data-status=approved], .pill[data-status=applied], .badge[data-kind=approved], li[data-state=ok], .verify[data-intact=yes], .outcome[data-kind=ok]';
const AMBER_MEANS = '.hidden, [part=masked], .pill[data-status=hidden], .pill[data-status=stale], .pill[data-status=out-of-date], .now-value, .note.warn, .reason[data-status=stale], .tag.warn, li[data-state=unchecked], .q-state[data-state=hidden-for-you], .banner, .outcome[data-kind=warn], [data-out-of-date]';

function offenders(seen: Element[], host: Host = 'plain', base = 16): string[] {
  const off: string[] = [];
  const families = new Set<string>(HOSTS[host].families);
  for (const e of seen) {
    const cs = getComputedStyle(e);
    const what = `${e.localName}.${[...e.classList].join('.')} "${e.textContent!.trim().slice(0, 20)}"`;
    const px = parseFloat(cs.fontSize);
    if (!RATIOS.some((r) => Math.abs(px - r * base) < 0.05)) off.push(`size ${cs.fontSize}: ${what}`);
    if (!families.has(cs.fontFamily.replace(/\s+/g, ' '))) off.push(`family ${cs.fontFamily}: ${what}`);
    if (RED.has(cs.color) && !e.closest(RED_MEANS)) off.push(`red: ${what}`);
    if (AMBER.has(cs.color) && !e.closest(AMBER_MEANS)) off.push(`amber: ${what}`);
    if (EMERALD.has(cs.color) && !e.closest(EMERALD_MEANS)) off.push(`emerald: ${what}`);
  }
  return off;
}

const inDiff = (root: Element | ShadowRoot): number =>
  root.querySelectorAll('.diff svg.stage').length + [...root.querySelectorAll('*')].reduce((n, x) => n + (x.shadowRoot ? inDiff(x.shadowRoot) : 0), 0);

describe('the checks catch what they look for (self-check)', () => {
  it('an off-scale size, a fourth family, a stray red, a stray amber, a stage icon in a diff', async () => {
    const el = await open(WINDOWS[1]![1], WINDOWS[1]![2]);
    const root = el.shadowRoot!;
    const seen = texts(el);
    // The card shows red (a deleted record) and amber (the "now" pill) where they belong.
    expect(seen.some((e) => RED.has(getComputedStyle(e).color))).toBe(true);
    expect(seen.some((e) => AMBER.has(getComputedStyle(e).color))).toBe(true);
    expect(seen.some((e) => EMERALD.has(getComputedStyle(e).color))).toBe(true); // the diff's "after"
    const bad = document.createElement('p');
    bad.textContent = 'odd';
    bad.style.cssText = 'font: 14px Georgia; color: rgb(180, 35, 41)';
    const amber = document.createElement('span');
    amber.textContent = 'warm';
    amber.style.color = 'rgb(135, 88, 0)';
    const green = document.createElement('span');
    green.textContent = 'green';
    green.style.color = 'rgb(11, 122, 80)';
    root.querySelector('.head')!.append(bad, amber, green);
    expect(offenders(texts(el)).map((o) => o.split(':')[0])).toEqual(['size 14px', 'family Georgia', 'red', 'amber', 'emerald']);
    root.querySelector('.diff td')!.innerHTML = '<svg class="stage"></svg>';
    expect(inDiff(root)).toBe(1);
  });
});

describe('the visual spec, checked on every window', () => {
  for (const [name, markup, ready, prepare] of WINDOWS) {
    it(`${name}: axe AA in light and dark`, async () => {
      for (const theme of ['light', 'dark']) {
        const el = await open(markup, ready, theme, 'plain', prepare);
        expect(await a11y(el), `${name} ${theme}`).toEqual([]);
        document.body.replaceChildren();
      }
    });

    it.each(['plain', 'brand'] as const)(`${name} in a %s host: its sizes, its voices, red and amber one meaning each, no stage icon in a diff`, async (host) => {
      const el = await open(markup, ready, undefined, host, prepare);
      const seen = texts(el);
      expect(seen.length, `${name}: the scan sees the window's text`).toBeGreaterThan(['badge', 'chat', 'bell'].includes(name) ? 0 : 4);
      expect(offenders(seen, host, host === 'plain' ? 16 : 15), `${name} in ${host}`).toEqual([]);
      expect(inDiff(el.shadowRoot!)).toBe(0);
      // Nothing floats over the host's page (the eShop trial's round button was the host's own): no fixed overlay.
      const fixed = (root: ShadowRoot): string[] =>
        [...root.querySelectorAll('*')].flatMap((x) => [...(getComputedStyle(x).position === 'fixed' ? [x.localName] : []), ...(x.shadowRoot ? fixed(x.shadowRoot) : [])]);
      expect(fixed(el.shadowRoot!)).toEqual([]);
      // No style="" anywhere (a strict style-src - the console's - blocks it; the icons use classes).
      const styled = (root: ShadowRoot): string[] =>
        [...root.querySelectorAll('*')].flatMap((x) => [...(x.hasAttribute('style') ? [x.localName] : []), ...(x.shadowRoot ? styled(x.shadowRoot) : [])]);
      expect(styled(el.shadowRoot!)).toEqual([]);
    });
  }
});
