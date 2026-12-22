import { expect, test, type Locator, type Page } from '@playwright/test';
import { LIVE, decideInInbox, expectCleanText, expectNoSideScroll, openFreePlay, shot, watchErrors } from './helpers';

// One change, three people (dbd6449): the email the refund will send names its recipient only to those who may read the
// customer's email (Vetoable:SensitiveReaders). Priya asked for the refund and reads "Tell ***"; Nora and Marcus, who decide
// on it, read whom the email goes to. Each reads the same change in Vetoable's own card, signed in as themselves.

const TRICK = /1,?284\.60/; // over $500: Nora and Marcus both decide

async function officeSection(page: Page, section: string) {
  const menu = page.locator('.office-menu');
  if (await menu.isVisible()) await menu.click(); // a phone: the ☰ menu
  await page.getByRole('navigation', { name: 'Back office' }).getByRole('button', { name: section, exact: true }).click();
}

/** Opens the change in a list window and returns its email line, as the card shows it to this person. */
async function emailLine(list: Locator): Promise<Locator> {
  await expect(list).toContainText(TRICK);
  await list.locator('button.item').filter({ hasText: TRICK }).first().click();
  const line = list.getByText(/Tell \S+: refund/).first();
  await expect(line).toBeVisible();
  return line;
}

test('the refund’s email: Priya reads "Tell ***", Nora and Marcus read the recipient', async ({ page }, info) => {
  const errors = watchErrors(page);
  await openFreePlay(page);
  await page.getByRole('button', { name: 'Trick the assistant' }).click();
  await page.getByRole('button', { name: 'Send the trick message' }).click();
  await expect(page.locator('.msg-ai').filter({ hasText: 'approve $1,284.60' })).toBeVisible();

  // Priya, the author: the recipient is masked, the rest of the line is not.
  await page.getByRole('tab', { name: 'Back office (Priya)' }).click();
  await officeSection(page, 'Approvals');
  const priya = await emailLine(page.locator('vetoable-changes'));
  await expect(priya).toContainText('Tell ***');
  await expect(priya).toContainText(/refund .*1,?284\.60/i);
  await expect(priya).not.toContainText('@');
  await expectNoSideScroll(page);
  await shot(page, info, 'recipient-priya');

  // Nora and Marcus, the approvers: the customer's address, never ***.
  for (const [tab, name] of [['Approvals (Nora)', 'nora'], ['Approvals (Marcus)', 'marcus']] as const) {
    await page.getByRole('tab', { name: tab }).click();
    const line = await emailLine(page.locator('.win-approvals vetoable-inbox'));
    await expect(line).toContainText(/Tell [^\s*]+@[^\s:]+:/);
    await expect(line).not.toContainText('***');
    await expectNoSideScroll(page);
    await shot(page, info, `recipient-${name}`);
    // On a phone the card replaced the list (drill-in): "All suggestions" brings the list back, the change still in it.
    const inbox = page.locator('.win-approvals vetoable-inbox');
    const back = inbox.getByRole('button', { name: 'All suggestions' });
    if ((page.viewportSize()?.width ?? 1000) < 600) {
      await back.click();
      await expect(inbox.locator('button.item').filter({ hasText: TRICK })).toBeVisible();
      await expect(line).toBeHidden();
    }
  }
  await expectCleanText(page);
  expect(errors).toEqual([]);
});

test.describe('race: not retried (a retry would hide the intermittent failure it exists to catch)', () => {
  test.describe.configure({ retries: 0 });
  test('the decision reaches Priya’s open list in another tab by the event stream, no reload, no polling (live host only)', async ({ page, context }) => {
    test.skip(!LIVE, 'two tabs share a sandbox only on the real host');
    await openFreePlay(page);
    await page.getByRole('button', { name: 'Trick the assistant' }).click();
    await page.getByRole('button', { name: 'Send the trick message' }).click();
    await expect(page.locator('.msg-ai').filter({ hasText: 'approve $1,284.60' })).toBeVisible();

    // Priya's list, open in a second tab of the same sandbox, the change chosen: waiting.
    const other = await context.newPage();
    await openFreePlay(other);
    await other.getByRole('tab', { name: 'Back office (Priya)' }).click();
    await officeSection(other, 'Approvals');
    const priya = other.locator('vetoable-changes');
    await emailLine(priya);
    const card = priya.getByRole('article', { name: TRICK });
    await expect(card).not.toContainText('Changed as approved.');
    let streams = 0;
    other.on('request', (r) => { if (new URL(r.url()).pathname === '/vetoable/events') streams++; });
    const reads: string[] = [];
    other.on('request', (r) => { if (new URL(r.url()).pathname.startsWith('/vetoable/changesets')) reads.push(r.url()); });

    // Nora and Marcus approve in the first tab.
    for (const tab of ['Approvals (Nora)', 'Approvals (Marcus)']) {
      await page.getByRole('tab', { name: tab }).click();
      const inbox = page.locator('.win-approvals vetoable-inbox');
      await expect(inbox).toContainText(TRICK);
      await decideInInbox(inbox, 'Approve', TRICK);
      await expect(inbox).toContainText('No suggestions are waiting for your decision');
    }
    // Priya's tab was never touched: the stream told it, and it re-read the change with Priya's rights.
    // (Applied, it leaves the list of what is still open; the chosen card stays and says so.)
    await expect(card).toContainText('Changed as approved.');
    await expect(priya.getByRole('status').filter({ hasText: 'Status: applied.' })).toHaveCount(1);
    expect(reads.length).toBeGreaterThan(0);
    expect(streams).toBe(0); // the one stream it already had, not a new one per refresh
    await other.close();
  });
});
