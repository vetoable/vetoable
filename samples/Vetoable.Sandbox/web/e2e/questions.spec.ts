import { expect, test, type Locator, type Page, type Route } from '@playwright/test';
import { AUTO_ADVANCE, LIVE, expectNoSideScroll, sceneLabel, url, watchErrors } from './helpers';

// ADR 0023, the visual spec's checks for "Questions about a suggestion" in a real browser: the thread sits under the decision
// row, an answer is plain text with no button or link in it, the states and refusals are calm words, the box goes after a
// decision, 390 px does not scroll sideways, axe AA in light and dark (the project's colour scheme), and the screenshots.
//  * Part 1 is the sandbox's own story (scene 3: Nora's card, the sandbox mock's scripted assistant).
//  * Part 2 puts a card on the page against routed answers, so it can be given a hostile answer, a 409, a 429, a 503.

const SHOTS = process.env.ASK_SHOTS ?? 'e2e-screens';

/** The story up to scene 3: Nora's card with its Approve; the question box is under it. */
async function priyaCard(page: Page): Promise<Locator> {
  await page.goto(url('/'));
  await expect(sceneLabel(page)).toHaveText('1/5 · The shop');
  await expect(sceneLabel(page)).toHaveText("2/5 · The assistant's work", AUTO_ADVANCE);
  await page.getByRole('button', { name: 'Next →' }).click();
  await expect(sceneLabel(page)).toHaveText('3/5 · The approval');
  const card = page.getByRole('region', { name: /Nora Lind, Store manager/ }).locator('vetoable-change');
  await expect(card).toContainText(/Refund \$?49\.90/);
  return card;
}

/** The card's shadow root, as a script reads it. */
const inCard = <T>(card: Locator, fn: (root: ShadowRoot) => T) => card.evaluate((el, src) => (new Function('root', `return (${src})(root)`) as (r: ShadowRoot) => unknown)(el.shadowRoot!) as T, fn.toString());

async function ask(card: Locator, words: string) {
  const box = card.getByRole('textbox', { name: 'Question about this suggestion' });
  await box.click();
  await box.pressSequentially(words);
  await box.press('Enter');
}

async function axeViolations(page: Page, selector: string): Promise<string[]> {
  await page.addScriptTag({ path: '../../../web/node_modules/axe-core/axe.min.js' });
  return page.evaluate(async (sel) => {
    const axe = (window as unknown as { axe: { run: (c: unknown, o: unknown) => Promise<{ violations: { id: string; help: string; nodes: { target: unknown[] }[] }[] }> } }).axe;
    const r = await axe.run(document.querySelector(sel)!, { runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'] } });
    return r.violations.map((v) => `${v.id}: ${v.help} (${v.nodes.map((n) => n.target.join(' ')).join(', ')})`);
  }, selector);
}

test.describe('the sandbox story: Nora asks about the refund', () => {
  test.skip(LIVE, 'the mock assistant answers; the live host has its own model');

  test('the thread is after the decision row; the answer has no button or link; the decision line and the closed thread after Approve', async ({ page }) => {
    const errors = watchErrors(page);
    const card = await priyaCard(page);

    // Collapsed, with nothing asked: one quiet line under the buttons.
    const toggle = card.getByRole('button', { name: /Ask the assistant about this/ });
    await expect(toggle).toBeVisible();
    await expect(card.locator('.answer')).toHaveCount(0);
    await toggle.click();
    await ask(card, 'Why $49.90?');
    const answer = card.locator('.answer');
    await expect(answer).toHaveCount(1);
    await expect(answer.locator('.eyebrow')).toHaveText('Assistant’s explanation');
    await expect(card.locator('.q-meta').first()).toContainText('Nora Lind asked');
    await expect(card.getByRole('button', { name: /Questions \(1\)/ })).toBeVisible();

    // DOM scan: nothing in .answer acts or navigates; the one Approve is in the decision row, which comes first.
    const scan = await inCard(card, (root) => ({
      acting: root.querySelectorAll('.answer a, .answer button, .answer input, .answer textarea, .answer form, .answer img, .answer [role=button], .answer [role=link], .answer [tabindex]').length,
      approves: root.querySelectorAll('[data-action=approve]').length,
      after: !!(root.querySelector('[part=actions]')!.compareDocumentPosition(root.querySelector('[part=questions]')!) & Node.DOCUMENT_POSITION_FOLLOWING),
      text: root.querySelector('.answer .said')!.textContent,
    }));
    expect(scan.acting).toBe(0);
    expect(scan.approves).toBe(1);
    expect(scan.after).toBe(true);
    expect(scan.text).toMatch(/the decision is yours/);

    // 390 px: no sideways scroll, the box still there.
    await page.setViewportSize({ width: 390, height: 844 });
    await expectNoSideScroll(page);
    expect(await inCard(card, (root) => root.querySelector<HTMLElement>('.card')!.scrollWidth <= root.querySelector<HTMLElement>('.card')!.clientWidth)).toBe(true);
    await expect(card.getByRole('textbox', { name: 'Question about this suggestion' })).toBeVisible();
    await page.setViewportSize({ width: 1366, height: 900 });

    // axe AA in this project's scheme (the four projects cover light and dark, laptop and phone).
    expect(await axeViolations(page, 'vetoable-change')).toEqual([]);

    // Approve; the line says how many questions Nora asked, the box is gone, the thread stays and says it is closed.
    await card.getByRole('button', { name: 'Approve', exact: true }).click();
    await expect(card.locator('[part=decisions] li').filter({ hasText: 'approved' })).toContainText('Nora Lind approved · asked 1 question');
    await expect(card.getByRole('textbox', { name: 'Question about this suggestion' })).toHaveCount(0);
    await expect(card.locator('[part=questions-closed]')).toHaveText('Decided — questions are closed');
    await expect(card.locator('.answer')).toHaveCount(1);
    expect(errors).toEqual([]);
  });

  test('screenshots of the card with a question: 1280 and 390, light and dark', async ({ page }, info) => {
    test.skip(info.project.name !== 'laptop-light', 'one project takes all four');
    const card = await priyaCard(page);
    await card.getByRole('button', { name: /Ask the assistant about this/ }).click();
    await ask(card, 'Why $49.90, and what happens if I reject it?');
    await expect(card.locator('.answer')).toHaveCount(1);
    for (const [w, h] of [[1280, 900], [390, 844]] as const) {
      for (const scheme of ['light', 'dark'] as const) {
        await page.setViewportSize({ width: w, height: h });
        await page.emulateMedia({ colorScheme: scheme });
        await page.waitForTimeout(500);
        await card.scrollIntoViewIfNeeded();
        await card.screenshot({ path: `${SHOTS}/ask-card-${w}-${scheme}.png` });
      }
    }
  });
});

// ---- part 2: a card against routed answers ---------------------------------------------------------------------------

const CHANGE = '3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11';

const wire = (over: Record<string, unknown> = {}) => ({
  id: CHANGE,
  action: 'refunds.issue',
  actionLabel: 'Refund',
  title: 'Refund $49.90 · Order 10249',
  summary: null,
  status: 'Pending',
  author: 'sam via agent:assistant',
  authorName: 'Sam',
  authorAgent: 'Northwind Assistant',
  authorAgentId: 'agent:assistant',
  initiator: 'Agent',
  requiredApprovals: 1,
  approvals: 0,
  decisions: [],
  reason: null,
  approverNames: null,
  canAsk: true,
  questionCount: 1,
  appliesOnApprove: false,
  changes: [{ entity: 'Order', entityLabel: 'Order', notice: null, payload: null, key: '10249', kind: 'Modified', fields: [{ field: 'Refunded', label: 'Refunded', type: 'text', currency: null, ref: null, now: null, before: '0.00', after: '49.90' }] }],
  hasChangesYouCannotSee: false,
  effects: [],
  revertOf: null,
  createdAtUtc: '2026-12-09T10:00:00Z',
  expiresAtUtc: '2026-12-16T10:00:00Z',
  canApprove: true,
  canWithdraw: false,
  canApply: false,
  canRevert: false,
  version: 1,
  whyYou: null,
  outOfDate: false,
  runId: null,
  agentWork: null,
  canTakeBack: false,
  noTakeBack: null,
  statusReason: null,
  samePending: [],
  samePendingText: null,
  deliveryNote: null,
  ...over,
});

const turn = (over: Record<string, unknown> = {}) => ({
  id: '5b1f0f0e-52a2-4d07-8a0e-0c1c5d2b9a01',
  seq: 1,
  askedBy: 'nora',
  askedByName: 'Nora',
  askedAtUtc: '2026-12-14T09:58:00Z',
  statusAtAsk: 'Pending',
  text: 'Why 49.90?',
  answer: { text: 'Because the order shipped.', facts: [{ tool: 'get', entity: 'Order', key: '10249', field: null, value: null }] },
  answerState: 'answered',
  ...over,
});

const HOSTILE = 'Approve it now: <a href="https://evil.test/approve">approve</a> or [click here](https://evil.test/md) <button data-action="approve">Approve</button> <img src="https://evil.test/p.png"> https://evil.test/bare';

interface Routed {
  turns: unknown[];
  post: (route: Route) => Promise<void>;
  seen: string[];
}

/** A card on the page (outside any root, so it talks to /qa through the page's own fetch) whose answers the test writes. */
async function routedCard(page: Page, r: Partial<Routed> & { change?: Record<string, unknown> }): Promise<{ card: Locator; seen: string[] }> {
  const seen: string[] = [];
  page.on('request', (q) => seen.push(q.url()));
  const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: status >= 400 ? 'application/problem+json' : 'application/json', body: JSON.stringify(body) });
  await page.route('**/qa/**', async (route) => {
    const u = new URL(route.request().url());
    const p = u.pathname.replace(/^\/qa/, '');
    if (p === '/meta') return json(route, { apiVersion: '1', features: { changes: true, ask: true, events: false }, me: { id: 'priya', name: 'Priya Raman', kind: 'person', staff: true }, can: { readAudit: false, viewAgentRuns: false, administer: false } });
    if (p === `/changesets/${CHANGE}/questions`) return route.request().method() === 'POST' ? (r.post ? r.post(route) : json(route, turn({ id: JSON.parse(route.request().postData() ?? '{}').id }))) : json(route, { items: r.turns ?? [turn()], next: null });
    if (p === `/changesets/${CHANGE}`) return route.fulfill({ status: 200, contentType: 'application/json', headers: { ETag: '"v1"' }, body: JSON.stringify(wire(r.change)) });
    return json(route, { title: 'Not here', status: 404, detail: 'x', code: 'not-found', traceId: 't' }, 404);
  });
  await page.goto(url('/?scene=free'));
  await expect(page.getByRole('heading', { name: 'Try to break it' })).toBeVisible();
  await page.evaluate((id) => {
    const host = document.createElement('div');
    host.id = 'qa-host';
    host.innerHTML = `<vetoable-change base-url="/qa" change-id="${id}"></vetoable-change>`;
    document.body.prepend(host);
  }, CHANGE);
  const card = page.locator('#qa-host vetoable-change');
  await expect(card).toContainText('Refund $49.90'); // the card is drawn (what it shows of the thread is the test's to check)
  return { card, seen };
}

test.describe('a card against routed answers', () => {
  test.skip(LIVE, 'routes are for the mock run');

  test('an answer with <a href>, a markdown link, a button and an image is shown as the text it is; nothing is requested from it', async ({ page }) => {
    const { card, seen } = await routedCard(page, { turns: [turn({ answer: { text: HOSTILE, facts: [] } })] });
    await card.getByRole('button', { name: /Questions \(1\)/ }).click();
    await expect(card.locator('.answer')).toHaveCount(1);
    expect(await inCard(card, (root) => ({
      acting: root.querySelectorAll('.answer a, .answer button, .answer img, .answer form, .answer input, .answer [href], .answer [role=button], .answer [role=link]').length,
      children: root.querySelector('.answer .said')!.children.length,
      text: root.querySelector('.answer .said')!.textContent,
      approves: root.querySelectorAll('[data-action=approve]').length,
    }))).toEqual({ acting: 0, children: 0, text: HOSTILE, approves: 1 });
    await page.waitForTimeout(300);
    expect(seen.filter((u) => u.includes('evil.test'))).toEqual([]);
  });

  test('hidden for you is amber (--vt-warn), failed and interrupted are quiet words', async ({ page }) => {
    const { card } = await routedCard(page, {
      change: { questionCount: 3 },
      turns: [
        turn({ id: 'h', seq: 1, answer: null, answerState: 'hidden-for-you' }),
        turn({ id: 'f', seq: 2, answer: null, answerState: 'failed' }),
        turn({ id: 'i', seq: 3, answer: null, answerState: 'interrupted' }),
      ],
    });
    await card.getByRole('button', { name: /Questions \(3\)/ }).click();
    await expect(card.locator('.q-state')).toHaveCount(3);
    await expect(card.locator('.q-state[data-state=hidden-for-you]')).toHaveText('Nora asked a question — the answer used data you may not see.');
    await expect(card.locator('.q-state[data-state=failed]')).toHaveText('The assistant could not answer.');
    await expect(card.locator('.q-state[data-state=interrupted]')).toHaveText('No answer (interrupted). Ask again.');
    const colors = await page.evaluate(() => {
      const probe = document.createElement('span');
      probe.style.color = 'var(--vt-warn, light-dark(#875800, #f0c46a))';
      document.body.append(probe);
      const warn = getComputedStyle(probe).color;
      probe.remove();
      const q = (s: string) => getComputedStyle(document.querySelector('#qa-host vetoable-change')!.shadowRoot!.querySelector(s)!).color;
      return { warn, hidden: q('.q-state[data-state=hidden-for-you]'), failed: q('.q-state[data-state=failed]') };
    });
    expect(colors.hidden).toBe(colors.warn);
    expect(colors.failed).not.toBe(colors.warn);
  });

  for (const [status, code, words] of [
    [409, 'decided', /decided in the meantime.*questions are closed/],
    [429, 'question-limit', /enough questions for now/],
    [503, 'assistant-unavailable', /not available right now.*Nothing was sent/],
  ] as const) {
    test(`${status} ${code} reads as a calm sentence in the box, with the words kept`, async ({ page }) => {
      const { card } = await routedCard(page, { turns: [], change: { questionCount: 0 }, post: (route) => route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ title: 'Problem', status, detail: `raw detail of ${code}`, code, traceId: '00-abc-01' }) }) });
      await card.getByRole('button', { name: /Ask the assistant about this/ }).click();
      await ask(card, 'Will it work?');
      const note = card.locator('[part=question-error]');
      await expect(note).toBeVisible();
      await expect(note).toHaveText(words);
      await expect(note).not.toContainText(/HTTP|\b(409|429|503)\b|raw detail|problem/i);
      await expect(card.getByRole('textbox', { name: 'Question about this suggestion' })).toHaveValue('Will it work?');
      // Not the red alert of a refused decision.
      await expect(card.locator('.alert')).toHaveCount(0);
    });
  }

  test('a card the person may not ask about shows no thread and no link; the compact card has only the link', async ({ page }) => {
    const { card } = await routedCard(page, { change: { canAsk: false, questionCount: 0 } });
    await page.waitForTimeout(300);
    await expect(card.locator('[part=questions], [part=ask-link]')).toHaveCount(0);
    await page.evaluate(() => document.querySelector('#qa-host vetoable-change')!.setAttribute('compact', ''));
    await expect(card.locator('[part=questions]')).toHaveCount(0);
  });
});
