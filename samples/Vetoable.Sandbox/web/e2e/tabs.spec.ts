import { expect, test, type Page } from '@playwright/test';
import { AUTO_ADVANCE, LIVE, openFreePlay, sceneLabel } from './helpers';

// QA pass 6, P1: another tab's Reset or Replay moves this tab to the new sandbox, and Vetoable's windows here move with it -
// they sign in to the new sandbox by themselves (its people's tokens), never sit on the old one's 410s until a reload.

const WRONG = 'Something went wrong';

/** Counts the old sandbox's 410s this tab still meets after a moment of grace. */
function gones(p: Page): () => number {
  let n = 0;
  p.on('response', (r) => { if (r.status() === 410 && new URL(r.url()).pathname.startsWith('/vetoable/')) n++; });
  return () => n;
}

async function trick(p: Page) {
  await p.getByRole('button', { name: 'Trick the assistant' }).click();
  await p.getByRole('button', { name: 'Send the trick message' }).click();
  await expect(p.locator('.msg-ai').filter({ hasText: 'approve $1,284.60' })).toBeVisible();
}

test.describe('race: not retried (a retry would hide the intermittent failure it exists to catch)', () => {
  test.describe.configure({ retries: 0 });
  test('another tab’s Reset: this tab’s inbox, audit and runs work in the new sandbox without a reload (live host only)', async ({ page, context }) => {
    test.skip(!LIVE, 'two tabs share a sandbox only on the real host');
    await openFreePlay(page);
    const other = await context.newPage();
    await openFreePlay(other);
    await other.getByRole('tab', { name: 'Approvals (Nora)' }).click();
    await expect(other.locator('vetoable-inbox')).toContainText('No suggestions are waiting for your decision');

    const answered = page.waitForResponse((r) => new URL(r.url()).pathname === '/sandbox/reset' && r.status() === 201);
    await page.getByRole('button', { name: '↺ Reset' }).click();
    await answered;
    await expect(other.getByText('This tab moved to the sandbox another tab just started.')).toBeVisible();
    const late = gones(other);

    // Something happens in the new sandbox (from the first tab); the second tab's windows show it, signed in there.
    await trick(page);
    const inbox = other.locator('vetoable-inbox');
    await expect(inbox).toContainText(/1,?284\.60/);
    await expect(inbox).not.toContainText(WRONG);
    const audit = other.locator('vetoable-audit');
    await expect(audit).toContainText(/entr(y|ies)/);
    await expect(audit).not.toContainText(WRONG);
    await other.getByRole('tab', { name: 'Back office (Priya)' }).click();
    const runs = other.locator('vetoable-agent-runs');
    await expect(runs).toContainText('refunds_issue');
    await expect(runs).not.toContainText(WRONG);
    expect(late()).toBe(0);
    await other.close();
  });
});

test.describe('race: not retried (a retry would hide the intermittent failure it exists to catch)', () => {
  test.describe.configure({ retries: 0 });
  test('another tab’s Replay: this tab’s story shows the new sandbox’s runs, not "0 runs" (live host only)', async ({ page, context }) => {
    test.skip(!LIVE, 'two tabs share a sandbox only on the real host');
    await openFreePlay(page);
    const other = await context.newPage();
    await openFreePlay(other);
    await other.getByRole('button', { name: 'Replay the story' }).click();
    // The first tab follows into the story and on to scene 2, where Priya's runs window lists the new sandbox's run.
    await expect(sceneLabel(page)).toHaveText("2/5 · The assistant's work", AUTO_ADVANCE);
    const runs = page.locator('vetoable-agent-runs');
    await expect(runs).toContainText('refunds_issue');
    await expect(runs).not.toContainText(WRONG);
    await expect(runs).not.toContainText(/\b0 runs\b/);
    await other.close();
  });
});
