import { expect, test, type Page, type Route } from '@playwright/test';
import { LIVE, url, watchErrors } from './helpers';

// The third eShop rehearsal, in a real browser, the shipped windows against routed answers (/r3):
//  3. a long reason: short in a compact card (title and screen reader keep it whole), whole in the full card
//  4. the first click on ✦ right after a page-to-page navigation whose view transition covers the page (eShop's
//     @view-transition { navigation: auto }): it opens
//  5. markdown emphasis in the AI's chat text is drawn as text; links and HTML stay text
//  6. the Log folds one suggestion's questions into "2 questions asked"

const CHANGE = '3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11';
const CONV = 'c_8f2d61b0a7e44c3e';
const REASON = 'Pre-weekend demand is selling the Adventurer GPS Watch quickly. Restocking 50 units brings stock from 100 to 150, under the 200-unit cap, so it stays in stock.';

const card = {
  id: CHANGE, action: 'stock.add', actionLabel: 'Restock', title: 'Restock · Adventurer GPS Watch · #99', summary: REASON,
  status: 'Pending', author: 'priya via agent:catalog', authorName: 'Priya', authorAgent: 'Catalog assistant', authorAgentId: 'agent:catalog', initiator: 'Agent',
  requiredApprovals: 1, approvals: 0, decisions: [], reason: null, approverNames: null, canAsk: false, questionCount: 0, appliesOnApprove: false,
  changes: [{ entity: 'CatalogItem', entityLabel: 'Catalog item', key: '99', kind: 'Modified', displayName: 'Adventurer GPS Watch', displayNameNow: null, notice: null, payload: null,
    fields: [{ field: 'AvailableStock', label: 'Available stock', type: 'number', currency: null, ref: null, now: null, before: '100', after: '150' }] }],
  hasChangesYouCannotSee: false, effects: [], revertOf: null, createdAtUtc: '2026-12-15T02:20:00Z', expiresAtUtc: '2026-12-22T02:20:00Z',
  canApprove: true, canWithdraw: false, canApply: false, canRevert: false, version: 1, whyYou: null, outOfDate: false, runId: null, agentWork: null,
  canTakeBack: false, noTakeBack: null, statusReason: null, samePending: [], samePendingText: null, deliveryNote: null,
};

const text = (t: string) => ({ kind: 'text', text: t, changeSetId: null, name: null, summary: null, requestId: null, status: null });
const msg = (id: string, role: 'me' | 'assistant', t: string) => ({ id, role, atUtc: '2026-12-15T02:00:00Z', clientMessageId: null, parts: [text(t)] });
const HOSTILE = '- **Restock:** add 50 units, from *100* to 150.\n- **Price:** [click](https://evil.test) <img src=x onerror="window.__pwned=1">';

const entry = (seq: number, event: string, actor: string, changeSetId = CHANGE) => ({
  seq, changeSetId, event, actor, actorName: actor, actorAgent: null, atUtc: `2026-12-15T02:0${seq}:00Z`, payloadJson: '{}',
  prevHash: seq === 1 ? '' : `h${seq - 1}`, hash: `h${seq}aaaaaaaaaaaaaaaa`, masked: false,
});
const log = [entry(1, 'Proposed', 'priya'), entry(2, 'Asked', 'marcus'), entry(3, 'Answered', 'marcus'), entry(4, 'Asked', 'marcus'), entry(5, 'Answered', 'marcus'), entry(6, 'Approved', 'marcus')];

async function routes(page: Page): Promise<void> {
  const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });
  await page.route('**/r3/**', async (route) => {
    const p = new URL(route.request().url()).pathname.replace(/^\/r3/, '');
    if (p === '/meta') return json(route, { apiVersion: '1', features: { changes: true, chat: true, audit: true, events: false }, me: { id: 'nora', name: 'Nora', kind: 'person', staff: true }, can: { readAudit: true, viewAgentRuns: false, administer: false } });
    if (p === `/changesets/${CHANGE}`) return route.fulfill({ status: 200, contentType: 'application/json', headers: { ETag: '"v1"' }, body: JSON.stringify(card) });
    if (p === '/agents/chat/conversations') return json(route, { items: [{ id: CONV }], next: null });
    if (p === `/agents/chat/conversations/${CONV}/messages`) return json(route, { items: [msg('m1', 'me', 'Restock and reprice it'), msg('a1', 'assistant', HOSTILE)], next: null });
    if (p === '/audit') return json(route, { items: log, next: null });
    if (p === '/audit/verify') return json(route, { intact: true, checked: 6, firstBroken: null, problems: [], entries: log.map((e) => ({ seq: e.seq, state: 'ok' })) });
    return route.fulfill({ status: 404, contentType: 'application/problem+json', body: JSON.stringify({ title: 'Not here', status: 404, detail: 'x', code: 'not-found', traceId: 't' }) });
  });
}

async function onPage(page: Page, markup: string, path = '/?scene=free'): Promise<void> {
  await page.goto(url(path));
  await expect(page.getByRole('heading', { name: 'Try to break it' })).toBeVisible();
  await page.evaluate((m) => {
    const host = document.createElement('div');
    host.id = 'r3-host';
    host.innerHTML = m;
    document.body.prepend(host);
  }, markup);
}

test.describe('rehearsal 3', () => {
  test.skip(LIVE, 'routes are for the mock run');

  test('a long reason: short at a sentence in the compact card (whole in its title), whole in the full card', async ({ page }) => {
    const errors = watchErrors(page);
    await routes(page);
    await onPage(page, `<vetoable-root base-url="/r3"><vetoable-change compact change-id="${CHANGE}"></vetoable-change><vetoable-change change-id="${CHANGE}"></vetoable-change></vetoable-root>`);
    const [compact, full] = [page.locator('#r3-host vetoable-change').nth(0), page.locator('#r3-host vetoable-change').nth(1)];
    const line = compact.locator('.compact-line [title]');
    await expect(line).toHaveAttribute('title', REASON);
    await expect(line.locator('[aria-hidden=true]')).toHaveText('Pre-weekend demand is selling the Adventurer GPS Watch quickly. …');
    await expect(full.locator('[part=summary]')).toHaveText(REASON);
    expect(errors).toEqual([]);
  });

  test('the AI\'s markdown is drawn as text: bold and bullets, never a link, an image or HTML', async ({ page }) => {
    await routes(page);
    await onPage(page, '<vetoable-root base-url="/r3"><vetoable-chat></vetoable-chat></vetoable-root>');
    const said = page.locator('#r3-host vetoable-chat [data-role=assistant] [part=chat-text]');
    await expect(said.locator('strong')).toHaveText(['Restock:', 'Price:']);
    await expect(said).toContainText('• Restock: add 50 units');
    await expect(said).toContainText('[click](https://evil.test)');
    await expect(said.locator('a, img')).toHaveCount(0);
    expect(await page.evaluate(() => (window as unknown as { __pwned?: number }).__pwned)).toBeUndefined();
  });

  test('the Log folds one suggestion\'s questions into one row that opens to every entry', async ({ page }) => {
    await routes(page);
    await onPage(page, '<vetoable-root base-url="/r3"><vetoable-audit></vetoable-audit></vetoable-root>');
    const group = page.locator('#r3-host vetoable-audit [part~=journal-group]');
    await expect(group.locator('summary .what')).toHaveText('2 questions asked');
    await group.locator('summary').click();
    await expect(group.locator('li[part=journal-entry]')).toHaveCount(4);
  });

  test.describe('race: not retried', () => {
    test.describe.configure({ retries: 0 }); // a retry would hide the intermittent failure this exists to catch
    test('the first click on ✦ while a view transition covers the page (as after eShop\'s page-to-page navigation) opens it', async ({ page }, info) => {
      test.skip(info.project.name.startsWith('phone'), 'one size is enough for the click');
      // A cross-document transition (eShop's @view-transition { navigation: auto }) cannot be started on cue here; a
      // same-document one covers the page the same way - its snapshot is on top, and clicks land on <html>. The real
      // page-to-page case was run against eShop itself (see the PR notes).
      await routes(page);
      await onPage(page, '<vetoable-root base-url="/r3"><vetoable-assistant console-path="/vetoable"></vetoable-assistant></vetoable-root>');
      const launcher = page.locator('vetoable-assistant [part=launcher]');
      await launcher.waitFor();
      const box = (await launcher.boundingBox())!;
      await page.evaluate(async () => {
        const s = document.createElement('style');
        s.textContent = '::view-transition-group(*), ::view-transition-old(*), ::view-transition-new(*) { animation-duration: 3s; }';
        document.head.append(s);
        const w = window as unknown as { __hits: string[] };
        w.__hits = [];
        document.addEventListener('click', (e) => w.__hits.push((e.composedPath()[0] as Element).localName), true);
        await (document as Document & { startViewTransition: (f: () => void) => { ready: Promise<void> } }).startViewTransition(() => {}).ready;
      });
      await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2); // the first click, while covered
      expect(await page.evaluate(() => (window as unknown as { __hits: string[] }).__hits)).toEqual(['html']); // it landed on the root, as in eShop
      await expect(launcher).toHaveAttribute('aria-expanded', 'true');
    });
  });
});
