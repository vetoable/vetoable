import { expect, test, type Locator, type Page, type Route } from '@playwright/test';
import { LIVE, url, watchErrors } from './helpers';

// The second eShop rehearsal, in a real browser on a real page (the sandbox's), with the shipped windows against routed
// answers (/r2): what a viewer saw, each fixed.
//  2. fact chips by record, at most three, "+N more" as plain text
//  3. an outbox row is "Will notify: …" only; its raw fields wait under More details
//  4. a UTC time reads in the viewer's zone, as the decisions do
//  5. the card dialog locks the page; a new answer's start comes to the top; More details comes into view
//  6. the assistant opens on the first click; typing never scrolls the page; an answer's start at the top of the lane
//  7. the panel leaves the host's top 64 px

const CHANGE = '3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11';
const CONV = 'c_8f2d61b0a7e44c3e';
const ISO = '2026-12-15T02:27:55.7265480Z';

const field = (name: string, before: string | null, after: string | null, type = 'text') => ({ field: name, label: name.replace(/([a-z])([A-Z])/g, '$1 $2'), type, currency: null, ref: null, now: null, before, after });

const wire = (over: Record<string, unknown> = {}) => ({
  id: CHANGE, action: 'price.change', actionLabel: 'Change price', title: 'Change price · Adventurer GPS Watch · #99', summary: 'Raise price about 5%',
  status: 'Pending', author: 'priya via agent:catalog', authorName: 'Priya', authorAgent: 'Catalog assistant', authorAgentId: 'agent:catalog', initiator: 'Agent',
  requiredApprovals: 2, approvals: 1, reason: null, approverNames: null, canAsk: true, questionCount: 1, appliesOnApprove: false,
  decisions: [{ approverId: 'marcus', approverName: 'Marcus', decision: 'Approve', atUtc: '2026-12-15T02:27:50Z', reason: null, askedQuestions: 1, selfApprovalInDevelopment: false }],
  changes: [
    {
      entity: 'IntegrationEventLogEntry', entityLabel: 'Integration event log entry', key: '+1', kind: 'Added', displayName: null, displayNameNow: null,
      notice: 'Will notify: ProductPriceChanged', payload: '{"ProductId":99,"NewPrice":209.99}',
      fields: [field('EventTypeName', null, 'eShop.Catalog.API.IntegrationEvents.Events.ProductPriceChangedIntegrationEvent'), field('CreationTime', null, ISO), field('State', null, '0')],
    },
    { entity: 'CatalogItem', entityLabel: 'Catalog item', key: '99', kind: 'Modified', displayName: 'Adventurer GPS Watch', displayNameNow: null, notice: null, payload: null, fields: [field('Price', '199.99', '209.99'), field('LastCountedAt', null, ISO)] },
  ],
  hasChangesYouCannotSee: false,
  effects: [{ kind: 'eshop.publish-events', text: 'Tell the other services about the new price' }],
  revertOf: null, createdAtUtc: '2026-12-15T02:20:00Z', expiresAtUtc: '2026-12-22T02:20:00Z',
  canApprove: true, canWithdraw: false, canApply: false, canRevert: false, version: 1, whyYou: null, outOfDate: false, runId: null, agentWork: null,
  canTakeBack: false, noTakeBack: null, statusReason: null, samePending: [], samePendingText: null, deliveryNote: null,
  ...over,
});

const facts = [
  ['CatalogItem', '99', 'Id', '99'], ['CatalogItem', '99', 'Price', '199.99'], ['CatalogItem', '99', 'AvailableStock', '100'],
  ['CatalogItem', '99', 'MaxStockThreshold', '200'], ['CatalogItem', '99', 'RestockThreshold', '10'],
  ['Order', '1', 'Total', '50'], ['Order', '2', 'Total', '60'], ['Order', '3', 'Total', '70'],
].map(([entity, key, f, value]) => ({
  tool: 'get', entity, key, field: f, value,
  // As the server sends them since rehearsal 3: the card's words.
  entityLabel: entity === 'CatalogItem' ? 'Catalog item' : entity,
  fieldLabel: f!.replace(/([a-z])([A-Z])/g, (_, a: string, b: string) => `${a} ${b.toLowerCase()}`),
  recordName: entity === 'CatalogItem' ? 'Adventurer GPS Watch' : null,
}));

const qturn = (over: Record<string, unknown> = {}) => ({
  id: '5b1f0f0e-52a2-4d07-8a0e-0c1c5d2b9a01', seq: 1, askedBy: 'marcus', askedByName: 'Marcus', askedAtUtc: '2026-12-15T02:25:00Z', statusAtAsk: 'Pending',
  text: 'Why 209.99?', answer: { text: 'The price goes from 199.99 to 209.99, about 5%. Stock is 100 of 200.', facts }, answerState: 'answered', ...over,
});

const chatMessage = (id: string, role: 'me' | 'assistant', text: string, clientMessageId: string | null = null) => ({
  id, role, atUtc: '2026-12-15T02:00:00Z', clientMessageId, parts: [{ kind: 'text', text, changeSetId: null, name: null, summary: null, requestId: null, status: null }],
});
const history = Array.from({ length: 10 }, (_, k) => [chatMessage(`me${k}`, 'me', `Earlier question ${k}`), chatMessage(`ai${k}`, 'assistant', `Earlier answer ${k}. `.repeat(8))]).flat();

async function routes(page: Page, opts: { slowMetaMs?: number } = {}): Promise<{ turns: unknown[] }> {
  const state = { turns: [qturn()] as unknown[] };
  const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });
  await page.route('**/r2/**', async (route) => {
    const req = route.request();
    const p = new URL(req.url()).pathname.replace(/^\/r2/, '');
    if (p === '/meta') {
      if (opts.slowMetaMs) await new Promise((r) => setTimeout(r, opts.slowMetaMs));
      return json(route, { apiVersion: '1', features: { changes: true, ask: true, chat: true, events: false }, me: { id: 'nora', name: 'Nora', kind: 'person', staff: true }, can: { readAudit: false, viewAgentRuns: false, administer: false } });
    }
    if (p === `/changesets/${CHANGE}/questions`) {
      if (req.method() === 'POST') {
        const b = JSON.parse(req.postData() ?? '{}') as { id: string; text: string };
        const long = Array.from({ length: 30 }, (_, k) => `Line ${k + 1}: the stock and the price, as the data says.`).join('\n');
        const t = qturn({ id: b.id, seq: state.turns.length + 1, text: b.text, askedByName: 'Nora', askedAtUtc: new Date().toISOString(), answer: { text: long, facts: [] } });
        state.turns.push(t);
        return json(route, t);
      }
      return json(route, { items: state.turns, next: null });
    }
    if (p === `/changesets/${CHANGE}`) return route.fulfill({ status: 200, contentType: 'application/json', headers: { ETag: '"v1"' }, body: JSON.stringify(wire()) });
    if (p === '/agents/chat/conversations') return json(route, { items: [{ id: CONV }], next: null });
    if (p === `/agents/chat/conversations/${CONV}/messages`) {
      if (req.method() === 'POST') {
        const b = JSON.parse(req.postData() ?? '{}') as { text: string; clientMessageId: string };
        return json(route, {
          conversationId: CONV,
          conversation: null,
          messages: [chatMessage(`m-${b.clientMessageId}`, 'me', b.text, b.clientMessageId), chatMessage(`a-${b.clientMessageId}`, 'assistant', 'The price goes up 5%, to 209.99.\nTwo people approve it.')],
        });
      }
      return json(route, { items: history, next: null });
    }
    return json(route, { title: 'Not here', status: 404, detail: 'x', code: 'not-found', traceId: 't' }, 404);
  });
  return state;
}

/** The sandbox's free-play page, made tall, with the windows put on it (outside any root: they talk to /r2). */
async function onPage(page: Page, markup: string): Promise<void> {
  await page.goto(url('/?scene=free'));
  await expect(page.getByRole('heading', { name: 'Try to break it' })).toBeVisible();
  await page.evaluate((m) => {
    const host = document.createElement('div');
    host.id = 'r2-host';
    host.innerHTML = m;
    document.body.prepend(host);
    const tall = document.createElement('div');
    tall.style.height = '3000px';
    document.body.append(tall);
  }, markup);
}

const shadow = <T>(el: Locator, fn: (root: ShadowRoot) => T) => el.evaluate((e, src) => (new Function('root', `return (${src})(root)`) as (r: ShadowRoot) => unknown)(e.shadowRoot!) as T, fn.toString());

test.describe('rehearsal 2: the card', () => {
  test.skip(LIVE, 'routes are for the mock run');

  test('one line for the outbox row, its raw row under More details; times in the viewer\'s zone; fact chips by record', async ({ page }) => {
    const errors = watchErrors(page);
    await routes(page);
    await onPage(page, `<vetoable-change base-url="/r2" change-id="${CHANGE}"></vetoable-change>`);
    const card = page.locator('#r2-host vetoable-change');
    await expect(card).toContainText('Will notify: ProductPriceChanged');
    const main = card.locator('[part=diff]').first();
    await expect(main).not.toContainText('IntegrationEvent');
    await expect(main.locator('[part=diff-row]')).toHaveCount(2); // the price and the time, never the outbox's rows
    // 4: the UTC time as the decisions read it - the viewer's zone, one format.
    const local = await page.evaluate((iso) => new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(iso.replace(/(\.\d{3})\d+/, '$1'))), ISO);
    await expect(main).toContainText(local);
    await expect(card.locator('[part=decisions] time')).toHaveText(await page.evaluate(() => new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date('2026-12-15T02:27:50Z'))));
    await expect(card).not.toContainText('T02:27');
    // 3: under More details, as written.
    await card.locator('details[part=more] > summary').click();
    await expect(card.locator('[part=log-rows]')).toContainText('ProductPriceChangedIntegrationEvent');
    // 2: chips by record.
    await card.getByRole('button', { name: /Questions \(1\)/ }).click();
    await expect(card.locator('.answer .fact')).toHaveText(['Adventurer GPS Watch · #99 · Price 199.99 · Available stock 100 · Max stock threshold 200', 'Order #1 · Total 50', 'Order #2 · Total 60']);
    await expect(card.locator('[part=facts-more]')).toHaveText('+2 more');
    expect(errors).toEqual([]);
  });

  test('the dialog locks the page behind it; a new answer\'s start is at its top; the lock goes with the dialog', async ({ page }, info) => {
    test.skip(info.project.name.startsWith('phone'), 'the laptop dialog');
    await routes(page);
    await onPage(page, '<span id="r2-anchor"></span>');
    await page.evaluate(() => scrollTo(0, 400));
    await page.evaluate((id) => {
      const d = document.createElement('vetoable-change-dialog') as HTMLElement & { changeId: string };
      d.changeId = id;
      d.setAttribute('base-url', '/r2');
      document.getElementById('r2-anchor')!.after(d);
    }, CHANGE);
    const dialog = page.locator('vetoable-change-dialog');
    await expect(dialog.locator('dialog[open]')).toHaveCount(1);
    expect(await page.evaluate(() => document.documentElement.style.overflow)).toBe('hidden');
    await page.mouse.move(40, 400);
    await page.mouse.wheel(0, 1500); // over the backdrop and at the dialog's end: the page stays
    await page.waitForTimeout(200);
    expect(await page.evaluate(() => scrollY)).toBe(400);

    const card = dialog.locator('vetoable-change');
    await expect(card).toContainText('Will notify');
    await card.getByRole('button', { name: /Questions \(1\)/ }).click();
    const box = card.getByRole('textbox', { name: 'Question about this suggestion' });
    await box.click();
    await box.pressSequentially('And the stock?');
    expect(await page.evaluate(() => scrollY)).toBe(400); // typing never moves the page
    await box.press('Enter');
    await expect(card.locator('.q-turn')).toHaveCount(2);
    await page.waitForTimeout(300);
    const at = await page.evaluate(() => {
      const d = document.querySelector('vetoable-change-dialog')!.shadowRoot!.querySelector('dialog')!;
      const c = d.querySelector('vetoable-change')!.shadowRoot!;
      const turns = c.querySelectorAll('.q-turn');
      const last = turns[turns.length - 1]!.getBoundingClientRect();
      const bar = d.querySelector('.bar')!.getBoundingClientRect();
      return { top: last.top - bar.bottom, visible: last.top < d.getBoundingClientRect().bottom };
    });
    expect(at.top).toBeGreaterThanOrEqual(0); // below the sticky Close bar, not under it
    expect(at.top).toBeLessThan(40); // and at the top, not its last line at the bottom
    await page.keyboard.press('Escape');
    await expect(dialog).toHaveCount(0);
    expect(await page.evaluate(() => document.documentElement.style.overflow)).toBe('');
  });
});

test.describe('rehearsal 2: the assistant in the app', () => {
  test.skip(LIVE, 'routes are for the mock run');
  test.describe.configure({ retries: 0 }); // a click-timing race test: a retry would hide the intermittent failure it exists to catch

  test('the first click as soon as the button shows opens it; the panel leaves the top 64 px; typing never scrolls the page; an answer\'s start at the top', async ({ page }, info) => {
    const phone = info.project.name.startsWith('phone');
    await routes(page, { slowMetaMs: 600 });
    await onPage(page, '<vetoable-root base-url="/r2"><vetoable-assistant console-path="/vetoable"></vetoable-assistant></vetoable-root>');
    await page.evaluate(() => scrollTo(0, 500));
    const el = page.locator('vetoable-assistant');
    const launcher = el.locator('[part=launcher]');
    await launcher.waitFor();
    await launcher.click(); // the first click, at once
    await expect(launcher).toHaveAttribute('aria-expanded', 'true');
    const panel = el.locator('[part=panel]');
    await expect(panel).toHaveAttribute('data-state', 'open');
    await page.waitForTimeout(250);
    const box = await panel.boundingBox();
    expect(box!.y).toBe(phone ? 0 : 64);

    const chat = el.locator('vetoable-chat');
    await expect(chat.locator('[data-role=me]')).toHaveCount(10);
    const input = chat.getByRole('textbox');
    await expect(input).toBeFocused();
    expect(await page.evaluate(() => scrollY)).toBe(500);
    await input.pressSequentially('Why 209.99, and who approves it?');
    expect(await page.evaluate(() => scrollY)).toBe(500);
    await input.press('Enter');
    await expect(chat.locator('[data-role=me]')).toHaveCount(11);
    await page.waitForTimeout(300);
    const where = await shadow(chat, (root) => {
      const lane = root.querySelector('.lane')!.getBoundingClientRect();
      const mine = [...root.querySelectorAll('.lane > [data-role=me]')].pop()!;
      const turn = mine.nextElementSibling!.getBoundingClientRect();
      return { turn: turn.top - lane.top, mineBottom: mine.getBoundingClientRect().bottom - lane.top };
    });
    expect(where.turn).toBeGreaterThanOrEqual(0);
    expect(where.turn).toBeLessThanOrEqual(10);
    expect(where.mineBottom).toBeLessThanOrEqual(0.5); // the question is above, whole - not cut at the edge
    expect(await page.evaluate(() => scrollY)).toBe(500);
  });
});
