// Screenshots of every window against the test server, for the visual spec's check 5 (1280 light, 360 dark). Skipped
// unless VITE_SHOTS names a folder: npm run shots -- <folder> (web/package.json), or VITE_SHOTS=<folder> npx vitest run.
import { afterEach, describe, it } from 'vitest';
import { page, userEvent } from 'vitest/browser';
import { $, $$, json, mount, until, wireChange } from './helpers.js';
import { agentRun, runSummary } from '../../client/test/runs-fixtures.js';
import { auditEntry, historyPage, summary, verifyOk } from '../../client/test/records-fixtures.js';
import { agentSees, profiles } from '../../client/test/agents-fixtures.js';
import { conversation, meta, turn } from '../../client/test/chat-fixtures.js';

const DIR = (import.meta.env as Record<string, string | undefined>).VITE_SHOTS;

function everything(admin = true) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      const p = u.pathname;
      if (p === '/vetoable/meta') return json(meta({ can: { readAudit: true, viewAgentRuns: true, administer: admin } }));
      if (p === '/vetoable/agents/runs') return json({ items: [runSummary(), runSummary({ id: 'trigger:9', actingFor: null, actingForName: null, kind: 'trigger', proposed: [], lastStep: 'Nothing to do' })], next: null });
      if (p.startsWith('/vetoable/agents/runs/')) return json(agentRun());
      if (p === '/vetoable/agents') return json(profiles());
      if (/^\/vetoable\/agents\/[^/]+\/view$/.test(p)) return json(agentSees());
      if (p.endsWith('/summary')) return json(summary());
      if (p.endsWith('/history')) return json(historyPage());
      if (p === '/vetoable/audit') return json({ items: [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved'), auditEntry(3, 'Applied')], next: null });
      if (p === '/vetoable/audit/verify') return json(verifyOk(3));
      if (p === '/vetoable/agents/chat/conversations' && init?.method === 'POST') return json(conversation(), { status: 201 });
      if (p.endsWith('/messages') && init?.method === 'POST') {
        const b = JSON.parse(String(init.body)) as { text: string; clientMessageId: string };
        return json(turn(b.text, b.clientMessageId));
      }
      if (p.endsWith('/messages')) return json({ items: [], next: null });
      return inner(i, init);
    }) as typeof fetch;
}

const WINDOWS: [string, string, (el: HTMLElement) => unknown][] = [
  ['run', '<vetoable-agent-run run-id="chat:sam:7f3a"></vetoable-agent-run>', (el) => $$(el, '[part~=step]').length > 2],
  ['card', '<vetoable-change change-id="3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11"></vetoable-change>', (el) => $(el, '[part=actions]')],
  ['card-compact', '<vetoable-change compact change-id="3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11"></vetoable-change>', (el) => $(el, '[part=actions]')],
  ['inbox', '<vetoable-inbox></vetoable-inbox>', (el) => $(el, 'vetoable-change') && $($(el, 'vetoable-change')!, '[part=actions]')],
  ['inbox-empty', '<vetoable-inbox data-empty></vetoable-inbox>', (el) => $(el, '[part=empty]')],
  ['badge', '<vetoable-record-badge entity="Order" key="10249"></vetoable-record-badge>', (el) => $(el, '[part=badge]')],
  ['history', '<vetoable-record-history entity="Order" key="10249"></vetoable-record-history>', (el) => $$(el, '[part=history-item]').length > 0],
  ['audit', '<vetoable-audit></vetoable-audit>', (el) => $$(el, '[part=journal-entry]').length > 0],
  ['agents', '<vetoable-agents></vetoable-agents>', (el) => $(el, '[part=agent-view]')],
  ['chat', '<vetoable-chat></vetoable-chat>', (el) => $(el, 'textarea')],
];

afterEach(() => {
  document.body.replaceChildren();
});

describe.skipIf(!DIR)('screenshots (check 5)', () => {
  for (const [w, h, theme] of [
    [1280, 900, 'light'],
    [360, 800, 'dark'],
  ] as const) {
    for (const [name, markup, ready] of WINDOWS) {
      it(`${name} ${w} ${theme}`, async () => {
        await page.viewport(w, h);
        document.documentElement.style.colorScheme = theme;
        document.body.style.cssText = `margin:0;padding:16px;background:${theme === 'dark' ? '#111214' : '#ffffff'}`;
        const changes = markup.includes('data-empty') ? [] : [wireChange()];
        const { el } = await mount<HTMLElement>(markup.replace('<vetoable-', `<vetoable-`).replace('>', ` theme="${theme}">`), changes, { wrap: everything(), width: w - 32 });
        await until(() => ready(el), 4000);
        if (name === 'chat') {
          await userEvent.click($(el, 'textarea')!);
          await userEvent.keyboard('Refund the vase on order 10249');
          await userEvent.click($$(el, 'button').find((b) => b.textContent?.trim() === 'Send')!);
          await until(() => $$(el, '[part~=message]').length > 1, 4000);
        }
        await new Promise((r) => setTimeout(r, 150));
        await page.screenshot({ path: `${DIR}/${name}-${w}-${theme}.png`, element: document.body });
      });
    }
  }
});
