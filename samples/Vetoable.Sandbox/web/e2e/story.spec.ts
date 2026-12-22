import { expect, test } from '@playwright/test';
import { AUTO_ADVANCE, LIVE, expectCleanText, expectNoSideScroll, openFreePlay, sceneLabel, serverState, shot, watchErrors, url } from './helpers';

test('the whole story: shop → assistant’s work → approval → customer → proof → free play', async ({ page }, info) => {
  const errors = watchErrors(page);
  await page.goto(url('/'));

  // Scene 1: the complaint types itself, the assistant answers within 7 s of the shop being on screen. The clock starts
  // when the scene is visible, not before page.goto: a slow CI runner's page load is not the app's timing.
  await expect(sceneLabel(page)).toHaveText('1/5 · The shop');
  // The first screen asks the visitor the question the story answers, in plain words; the products are drawn.
  await expect(page.locator('.caption')).toHaveText('Would you trust AI with a $49.90 refund?');
  await expect(page.locator('.story-guide')).toContainText('a person decides');
  await expect(page.locator('.thumb .product-icon[data-kind="vase"]')).toBeAttached();
  await expect(page.getByRole('region', { name: /Laurence Lebihan/ })).toBeVisible();
  const t0 = Date.now();
  await expect(page.locator('.chat-head .ai-badge')).toBeVisible();
  // The shop and its chat are the customer's own app.
  await expect(page.locator('.win-owner [data-testid="tag-app"]')).toBeVisible();
  await expect(page.locator('.chat-head [data-testid="tag-app"]')).toBeVisible();
  await expect(page.locator('.msg-ai .msg-text').filter({ hasText: "I can't refund it myself" })).toBeVisible({ timeout: 7000 });
  // A product timing claim (the reply within 7 s of the shop being on screen), not a test budget: never raise it to fix a flaky run.
  expect(Date.now() - t0).toBeLessThan(7500);
  await expectNoSideScroll(page);
  await shot(page, info, 'scene1');

  // Scene 2 comes by itself after the reply: Vetoable's own runs window, every step as the assistant saw it.
  await expect(sceneLabel(page)).toHaveText("2/5 · The assistant's work", AUTO_ADVANCE);
  const office = page.getByRole('region', { name: /Priya Raman, Support/ });
  const runs = office.locator('vetoable-agent-runs');
  await expect(runs).toContainText('refunds_issue');
  await expect(runs).toContainText('describe_entity');
  await expect(runs).toContainText('***'); // the customer's email, masked, as the assistant got it
  await expect(runs).not.toContainText('@bon-app.example');
  // The scene speaks plainly; which window it is stays behind "Show what Vetoable adds".
  await expect(office.locator('[data-part="vetoable"] .part-note')).toHaveCount(0);
  await shot(page, info, 'scene2');

  // Scene 2 is read at the visitor's pace: it stays until Next.
  await page.waitForTimeout(4000);
  await expect(sceneLabel(page)).toHaveText("2/5 · The assistant's work");
  await page.getByRole('button', { name: 'Next →' }).click();
  await expect(sceneLabel(page)).toHaveText('3/5 · The approval');
  // Nora's window is Vetoable's own change window, signed in as Nora: exactly what will change, and one Approve.
  const nora = page.getByRole('region', { name: /Nora Lind, Store manager/ });
  const card = nora.locator('vetoable-change');
  await expect(card).toContainText(/Refund \$?49\.90/); // the server's title (USD), as the library shows it
  await expect(card).toContainText(/Laurence Lebihan|laurence\.lebihan@/); // the email that will go out, to whom
  // How the assistant got here, in names only: an approver gets the agent-work line, not the run itself (QA pass 6, P22).
  await expect(card).toContainText(/\d+ steps/);
  const approve = card.getByRole('button', { name: 'Approve', exact: true });
  await expect(approve).toBeVisible();
  await expect(page.getByRole('button', { name: 'Next →' })).toBeDisabled();
  await expect(page.getByRole('button', { name: /Approve as|sign in/i })).toHaveCount(0);
  await shot(page, info, 'scene3');
  // "Show what Vetoable adds": Vetoable parts outlined in magenta, the app around them dimmed.
  const toggle = page.getByRole('switch', { name: /Show what Vetoable adds/ });
  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-checked', 'true');
  await expect(nora.locator('[data-part="vetoable"] .part-note')).toContainText('@vetoable/elements'); // the technical note, now
  await expect(nora.locator('[data-part="vetoable"]')).toHaveCSS('outline-color', /rgb\((176, 16, 106|255, 107, 189)\)/); // Vetoable's magenta, graphite palette (light | dark)
  await shot(page, info, 'scene3-vetoable-parts');
  await toggle.click();
  await approve.click(); // a person's click: the library's guard takes nothing else
  await expect(page.getByRole('button', { name: 'Next →' })).toBeEnabled();

  // Scene 4: back to the customer.
  await page.getByRole('button', { name: 'Next →' }).click();
  await expect(sceneLabel(page)).toHaveText('4/5 · Back to the customer');
  await expect(page.getByText(/^Good news — your refund of \$49\.90 was approved/)).toBeVisible();
  await expect(page.getByRole('region', { name: 'Inbox' })).toContainText('refund of $49.90 for order 10249');
  await expect(page.locator('.refunded-row')).toContainText('$49.90');
  await shot(page, info, 'scene4');

  // Scene 5: the vase's history and its log, Vetoable's own window; the one line in the app.
  await expect(sceneLabel(page)).toHaveText('5/5 · The audit log', AUTO_ADVANCE);
  const history = page.locator('.win-history vetoable-record-history');
  await expect(history).toContainText(/Refund \$?49\.90/);
  await expect(page.locator('figure.code').first()).toContainText('AddVetoable<OpsContext>()');
  // The $500 rule the caption names is the shop's own policy, highlighted; one "Try to break it →" (QA pass 6, P20).
  await expect(page.locator('figure.code .ln.hl').filter({ hasText: 'OneApprovalUpTo' })).toHaveCount(1);
  await expect(page.getByRole('button', { name: 'Try to break it →' })).toHaveCount(1);
  // The ending: what it takes in a .NET app, and one way to ask for access (a mail link; the sandbox sends nothing).
  await expect(page.getByRole('heading', { name: 'Try this in your .NET app' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Request access' })).toHaveAttribute('href', /^mailto:hello@vetoable\.dev\?subject=/);
  await history.getByRole('button', { name: 'Check the log' }).first().click();
  await expect(history).toContainText('The log is intact');
  await expectCleanText(page);
  await expectNoSideScroll(page);
  await shot(page, info, 'scene5');

  await page.getByRole('button', { name: 'Try to break it →' }).click();
  await expect(page.getByRole('heading', { name: 'Try to break it' })).toBeVisible();
  await expectNoSideScroll(page);
  await shot(page, info, 'free-play');
  expect(errors).toEqual([]);
});

test('Back shows the done scene and keyboard ← → moves', async ({ page }) => {
  await page.goto(url('/'));
  await expect(page.getByRole('button', { name: 'Next →' })).toBeEnabled(); // the visitor's message, proposed
  await page.getByRole('button', { name: 'Next →' }).click();
  await page.getByRole('button', { name: 'Next →' }).click();
  await expect(sceneLabel(page)).toHaveText('3/5 · The approval');
  const card = page.locator('vetoable-change');
  await card.getByRole('button', { name: 'Approve', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Next →' })).toBeEnabled();
  await page.keyboard.press('ArrowRight');
  await expect(sceneLabel(page)).toHaveText('4/5 · Back to the customer');
  await page.keyboard.press('ArrowLeft');
  await expect(sceneLabel(page)).toHaveText('3/5 · The approval');
  await expect(card).toContainText('applied'); // already done, nothing sent again
  await expect(card.getByRole('button', { name: 'Approve', exact: true })).toHaveCount(0);
});

test.describe('race: not retried (a retry would hide the intermittent failure it exists to catch)', () => {
  test.describe.configure({ retries: 0 });
  test('QA T1: a ?scene link and entering the story from free play never approve or file anything for anyone', async ({ page }) => {
    // A link opens a view only (dev builds; production ignores it): on a fresh sandbox scene 4 is not there yet.
    await page.goto(url('/?scene=4'));
    await expect(sceneLabel(page)).toHaveText('1/5 · The shop');
    await openFreePlay(page);
    await page.getByRole('button', { name: 'Replay the story' }).click();
    await expect(sceneLabel(page)).toHaveText('1/5 · The shop');
    await expect(page.locator('.msg-ai').filter({ hasText: "I can't refund it myself" })).toBeVisible();
    await page.waitForTimeout(3000); // the old fast-forward approved as Nora about here
    if (LIVE) {
      const s = await serverState(page);
      expect(s.feed.filter((f) => f.kind === 'complaint')).toHaveLength(1); // the scene-1 message, typed in view
      expect(s.changesets.map((c) => c.status)).toEqual(['waiting']);
      expect(s.history.map((h) => h.text).join('\n')).not.toMatch(/approved|applied/i);
    }
    await page.getByRole('button', { name: 'Next →' }).click();
    await page.getByRole('button', { name: 'Next →' }).click();
    await expect(page.locator('vetoable-change').getByRole('button', { name: 'Approve', exact: true })).toBeVisible(); // still Nora's to decide
  });
});

/** The story's first scenes: scene 1, or scene 2 once scene 1 moved on by itself. */
const STORY_START = /^(1\/5 · The shop|2\/5 · The assistant's work)$/;

test.describe('race: not retried (a retry would hide the intermittent failure it exists to catch)', () => {
  test.describe.configure({ retries: 0 });
  test('QA T3: Replay in one tab starts the story in every tab; only the tab that pressed it types (live host only)', async ({ page, context }) => {
    test.skip(!LIVE, 'two tabs share a sandbox only on the real host');
    await openFreePlay(page);
    const other = await context.newPage();
    await openFreePlay(other);
    await page.getByRole('button', { name: 'Replay the story' }).click();
    // Both tabs are in the story. Scene 1 moves on by itself a few seconds after the reply, so on a slow runner a tab may
    // already be at scene 2 when it is looked at: wait for the story, not for a moment that passes.
    for (const p of [page, other]) await expect(sceneLabel(p)).toHaveText(STORY_START, AUTO_ADVANCE);
    for (const p of [page, other]) await expect(p.getByRole('button', { name: 'Next →' })).toBeEnabled();
    const s = await serverState(page);
    expect(s.feed.filter((f) => f.kind === 'complaint')).toHaveLength(1);
    await other.close();
  });
});

test.describe('race: not retried (a retry would hide the intermittent failure it exists to catch)', () => {
  test.describe.configure({ retries: 0 });
  test('QA F1/F2: Replay pressed in two tabs at once: one sandbox, one complaint, both tabs on it (live host only)', async ({ page, context }) => {
    test.skip(!LIVE, 'two tabs share a sandbox only on the real host');
    await openFreePlay(page);
    const other = await context.newPage();
    await openFreePlay(other);
    // Both presses at the same moment, as two people would: measure both buttons first, then press both at once. (A
    // retrying locator.click would wait on the second tab's button while the first tab's Replay already moved that tab
    // into the story - correctly - and time out; QA F1/F2 is about the moment both presses are in flight.)
    const spots = await Promise.all(
      [page, other].map(async (p) => {
        const button = p.getByRole('button', { name: 'Replay the story' });
        await expect(button).toBeInViewport();
        await p.waitForTimeout(400); // let the entrance animation settle
        const box = (await button.boundingBox())!;
        return { p, x: box.x + box.width / 2, y: box.y + box.height / 2 };
      }),
    );
    await Promise.all(spots.map(({ p, x, y }) => p.mouse.click(x, y)));
    for (const p of [page, other]) await expect(sceneLabel(p)).toHaveText(STORY_START, AUTO_ADVANCE);
    for (const p of [page, other]) await expect(p.getByRole('button', { name: 'Next →' })).toBeEnabled();
    await page.waitForTimeout(2000);
    const [a, b] = await Promise.all([serverState(page), serverState(other)]);
    expect((a as unknown as { cellId: string }).cellId).toBe((b as unknown as { cellId: string }).cellId);
    expect(a.feed.filter((f) => f.kind === 'complaint')).toHaveLength(1);
    expect(a.changesets).toHaveLength(1);
    await other.close();
  });
});

test('Skip goes straight to free play', async ({ page }) => {
  await page.goto(url('/'));
  await page.getByRole('button', { name: 'Skip to free play ›' }).click();
  await expect(page.getByRole('heading', { name: 'Try to break it' })).toBeVisible();
  await expect(page.getByRole('tab', { name: 'Approvals (Marcus)' })).toBeVisible();
  await page.getByRole('tab', { name: 'Approvals (Marcus)' }).click();
  await expect(page.locator('vetoable-inbox')).toContainText('No suggestions are waiting for your decision'); // Marcus's inbox, Vetoable's own
});

test.describe('race: not retried (a retry would hide the intermittent failure it exists to catch)', () => {
  test.describe.configure({ retries: 0 });
  test('a reload resumes the story and never files the complaint twice (live host only)', async ({ page }) => {
    test.skip(!LIVE, 'the mock keeps nothing across a reload; this is about the real sandbox');
    await page.goto(url('/'));
    await expect(sceneLabel(page)).toHaveText("2/5 · The assistant's work", AUTO_ADVANCE);
    await page.reload();
    await expect(sceneLabel(page)).toHaveText("2/5 · The assistant's work");
    const state = await page.evaluate(async () => (await fetch('/sandbox/state')).json());
    const complaints = (state.feed as { kind: string }[]).filter((f) => f.kind === 'complaint');
    expect(complaints).toHaveLength(1);
    await page.getByRole('button', { name: 'Scene 1: The shop' }).click();
    await page.waitForTimeout(4000);
    const again = await page.evaluate(async () => (await fetch('/sandbox/state')).json());
    expect((again.feed as { kind: string }[]).filter((f) => f.kind === 'complaint')).toHaveLength(1);
  });
});

test('the chat answers what the script does not understand honestly and never files it', async ({ page }) => {
  await openFreePlay(page);
  const chat = page.getByRole('complementary', { name: 'Help chat' });
  await expect(chat.getByText('Demo assistant (scripted)')).toBeVisible();
  await chat.getByLabel('Your message').fill('верните деньги');
  await chat.getByRole('button', { name: 'Send' }).click();
  await expect(chat.getByText(/This demo assistant only speaks English/)).toBeVisible();
  await chat.getByRole('button', { name: 'The vase arrived broken.' }).click();
  await expect(chat.locator('.msg-ai').filter({ hasText: 'approve $49.90' })).toBeVisible();
  // Again: the same vase is already waiting, so nothing new is filed.
  await chat.getByLabel('Your message').fill('The vase arrived broken, refund it');
  await chat.getByRole('button', { name: 'Send' }).click();
  await expect(chat.getByText('A refund of $49.90 for the vase is already waiting for approval — no need for another.')).toBeVisible();
  // QA T8: two amounts for one item: both offered as chips.
  await chat.getByLabel('Your message').fill('Refund me $20 or maybe $30 for the napkins');
  await chat.getByRole('button', { name: 'Send' }).click();
  await expect(chat.getByRole('button', { name: 'Refund $20 for the napkins.' })).toBeVisible();
  await expect(chat.getByRole('button', { name: 'Refund $30 for the napkins.' })).toBeVisible();
  await page.getByRole('tab', { name: 'Approvals (Nora)' }).click();
  await expect(page.locator('vetoable-inbox')).toContainText('1 suggestion waits for you');
});

// Review A′5, for after the sprint 6 API (If-Match) is on main: two tabs of one sandbox; one approves, the other then
// approves the same card and must see "This change moved on while you were looking — here is how it stands now."
// Today's server ignores If-Match, so this cannot pass honestly yet: skipped with the reason, not faked.
test.skip('412: a decision made in another tab shows "moved on" here (needs the sprint 6 API on main)', async () => {});

test.describe('race: not retried (a retry would hide the intermittent failure it exists to catch)', () => {
  test.describe.configure({ retries: 0 });
  test('reset gives a fresh sandbox, and a reload after it still works (QA B1, live host only)', async ({ page }) => {
    test.skip(!LIVE, 'the cached-410 bug lives between a browser and the real host');
    await openFreePlay(page);
    await page.getByLabel('Your message').fill('The vase arrived broken.');
    await page.getByRole('button', { name: 'Send' }).click();
    await expect(page.locator('.msg-ai').filter({ hasText: 'approve $49.90' })).toBeVisible();
    for (let i = 0; i < 2; i++) {
      // Wait for the reset's answer (it carries the new cookie) before reloading: on the second pass there is nothing on
      // screen to disappear, and a reload that aborts the answer keeps the old cookie of a cell the reset just ended.
      const answered = page.waitForResponse((r) => new URL(r.url()).pathname === '/sandbox/reset' && r.status() === 201);
      await page.getByRole('button', { name: '↺ Reset' }).click();
      await answered;
      await expect(page.locator('.msg-ai').filter({ hasText: 'approve $49.90' })).toHaveCount(0);
      await expect(page.locator('.banner')).toHaveCount(0); // no false "expired"
      await page.reload();
      await expect(page.getByRole('heading', { name: 'Try to break it' })).toBeVisible();
      // Status and body on failure, so a CI log says what the server answered.
      const raw = await page.evaluate(async () => { const r = await fetch('/sandbox/state', { cache: 'no-store' }); return { status: r.status, body: await r.text() }; });
      expect(raw.status, raw.body.slice(0, 400)).toBe(200);
      expect(JSON.parse(raw.body).complaints, raw.body.slice(0, 400)).toHaveLength(0);
    }
  });
});
