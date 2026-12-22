// Screenshots of the console as MapVetoableConsole serves it (the page attribute, a plain page), at 1280 and 390, on
// Approvals and the Log. Skipped unless VITE_SHOTS names a folder (npm run shots).
import { afterEach, describe, it } from 'vitest';
import { page } from 'vitest/browser';
import { $, $$, json, mount, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';
import { auditEntry } from '../../client/test/records-fixtures.js';

const DIR = (import.meta.env as Record<string, string | undefined>).VITE_SHOTS;
const ALL = { changes: true, records: true, audit: true, agentRuns: true, agents: true, chat: true, events: false };

function server(inner: typeof fetch) {
  return (async (i: RequestInfo | URL, init?: RequestInit) => {
    const p = new URL(String(i), location.href).pathname;
    if (p === '/vetoable/meta') return json(meta({ features: ALL, can: { readAudit: true, viewAgentRuns: true, administer: true } }));
    if (p === '/vetoable/audit') return json({ items: [auditEntry(1, 'Proposed'), auditEntry(2, 'Approved'), auditEntry(3, 'Applied')], next: null });
    return inner(i, init);
  }) as typeof fetch;
}

afterEach(() => {
  document.body.replaceChildren();
  history.replaceState(null, '', location.pathname + location.search);
});

const PRIYA = { id: 'priya', name: 'Priya', kind: 'person', staff: true };
const MARCUS = { id: 'marcus', name: 'Marcus', kind: 'person', staff: true };
const ASSISTANT = { authorName: 'Priya', authorAgent: 'Catalog assistant' };

/** One suggestion, consistent: its title, reason, diff and effect are about the same watch. */
const priceChange = () =>
  wireChange({
    ...ASSISTANT,
    id: '55555555-5555-4555-8555-555555555555',
    action: 'catalog.change-price',
    actionLabel: 'Change price',
    title: 'Change price · Adventurer GPS Watch · #99',
    summary: 'Demand is high before the weekend',
    requiredApprovals: 2,
    whyYou: { code: 'money', params: { required: '2' }, text: 'It moves money, so it needs 2 approvals.' },
    changes: [{ entity: 'CatalogItem', entityLabel: 'Catalog item', key: '99', displayName: 'Adventurer GPS Watch', kind: 'Modified', fields: [{ field: 'Price', before: '199.99', after: '219.00', type: 'money', currency: 'USD' }] }],
    effects: [{ kind: 'eshop.publish-events', text: 'Tell the other services about the new price' }],
  } as never);

const restock = (over: Record<string, unknown> = {}) =>
  wireChange({
    ...ASSISTANT,
    id: '66666666-6666-4666-8666-666666666666',
    action: 'catalog.restock',
    actionLabel: 'Restock',
    title: 'Restock · Adventurer GPS Watch · #99',
    summary: 'Only 3 left; the weekend order is due',
    changes: [{ entity: 'CatalogItem', entityLabel: 'Catalog item', key: '99', displayName: 'Adventurer GPS Watch', kind: 'Modified', fields: [{ field: 'Stock', before: '100', after: '200', type: 'number' }] }],
    effects: [{ kind: 'eshop.publish-events', text: 'Tell the other services about the new stock' }],
    ...over,
  } as never);

const decided = () =>
  restock({
    id: '44444444-4444-4444-8444-444444444444',
    status: 'Rejected',
    canApprove: false,
    decisions: [{ approverId: 'marcus', approverName: 'Marcus', decision: 'Reject', atUtc: '2026-12-14T10:00:00Z', reason: 'Not before the sale' }],
  });

/** The product map's screens (14.12): Inbox for an approver, Asked by you for the asker, History; light and dark. */
describe.skipIf(!DIR)('the console after the product map (screenshots)', () => {
  for (const [w, h] of [
    [1280, 860],
    [390, 844],
  ] as const)
    for (const theme of ['light', 'dark'])
      for (const [name, hash, me, changes] of [
        ['inbox', '#/inbox', MARCUS, () => [priceChange()]],
        ['asked-by-you', '#/inbox/mine', PRIYA, () => [restock({ canApprove: false, canWithdraw: true, approverNames: ['Nora', 'Marcus'] })]],
        ['history', '#/history', MARCUS, () => [decided()]],
      ] as const)
        it(`${name} ${w} ${theme}`, async () => {
          await page.viewport(w, h);
          location.hash = hash;
          const m = (inner: typeof fetch) =>
            (async (i: RequestInfo | URL, init?: RequestInit) =>
              new URL(String(i), location.href).pathname === '/vetoable/meta'
                ? json(meta({ features: ALL, me, can: me.id === 'marcus' ? { readAudit: true, viewAgentRuns: true, administer: true } : { readAudit: false, viewAgentRuns: false, administer: false } }))
                : inner(i, init)) as typeof fetch;
          const { el } = await mount<HTMLElement>(`<vetoable-console page theme="${theme}" heading="AdventureWorks · Suggestions" app-path="/"></vetoable-console>`, changes(), { wrap: m, width: w });
          await until(() => {
            const list = $(el, 'main vetoable-inbox, main vetoable-changes');
            const card = list && $(list, 'vetoable-change');
            return card && $(card, '[part=status-line]');
          }, 4000);
          await new Promise((r) => setTimeout(r, 150));
          await page.screenshot({ path: `${DIR}/w-${name}-${w}-${theme}.png`, element: document.body });
        });
});

describe.skipIf(!DIR)('the console (screenshots)', () => {
  for (const [w, h] of [
    [1280, 860],
    [390, 844],
  ] as const) {
    for (const section of ['inbox', 'admin/log']) {
      it(`${section} ${w}`, async () => {
        await page.viewport(w, h);
        location.hash = `#/${section}`;
        const { el } = await mount<HTMLElement>('<vetoable-console page heading="Northwind approvals" app-path="/"></vetoable-console>', [wireChange()], { wrap: server, width: w });
        await until(() => $$(el, 'nav a').length === 6, 4000);
        if (section === 'inbox') await until(() => $(el, 'vetoable-inbox') && $$($(el, 'vetoable-inbox')!, '[part=item]').length > 0, 4000);
        else await until(() => $(el, 'vetoable-audit') && $$($(el, 'vetoable-audit')!, '[part=journal-entry]').length > 0, 4000);
        await new Promise((r) => setTimeout(r, 150));
        await page.screenshot({ path: `${DIR}/console-${section.replace('/', '-')}-${w}.png`, element: document.body });
      });
    }
  }
});

/** Settings (ADR 0030 step 1): what needs attention on top, the groups, light and dark, a laptop and a phone. */
describe.skipIf(!DIR)('the console: Settings (screenshots)', () => {
  for (const [w, h] of [
    [1280, 1400],
    [390, 1400],
  ] as const)
    for (const theme of ['light', 'dark'])
      it(`settings ${w} ${theme}`, async () => {
        const { settings } = await import('../../client/test/settings-fixtures.js');
        await page.viewport(w, h);
        location.hash = '#/admin/settings';
        const m = (inner: typeof fetch) =>
          (async (i: RequestInfo | URL, init?: RequestInit) => {
            const p = new URL(String(i), location.href).pathname;
            if (p === '/vetoable/meta') return json(meta({ features: { ...ALL, settings: true }, me: { id: 'nora', name: 'Nora', kind: 'person', staff: true }, can: { readAudit: true, viewAgentRuns: true, administer: true, viewSettings: true } }));
            if (p === '/vetoable/settings') return json(settings());
            return inner(i, init);
          }) as typeof fetch;
        const { el } = await mount<HTMLElement>(`<vetoable-console page theme="${theme}" heading="Northwind approvals" app-path="/"></vetoable-console>`, [wireChange()], { wrap: m, width: w });
        await until(() => $(el, 'main vetoable-settings') && $$($(el, 'main vetoable-settings')!, '[part=item]').length > 0, 4000);
        // Folded is how it opens; the first group opened shows a setting's look.
        ($(el, 'main vetoable-settings')!.shadowRoot!.querySelector('details[part=group] summary') as HTMLElement).click();
        await new Promise((r) => setTimeout(r, 150));
        await page.screenshot({ path: `${DIR}/console-settings-${w}-${theme}.png`, element: document.body });
      });
});
