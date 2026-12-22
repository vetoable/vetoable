import { expect, test, type Page } from '@playwright/test';
import { expectNoSideScroll, openFreePlay, shot, watchErrors } from './helpers';

// QA pass 6, P7: a window's link asks the app to open a change (vetoable-open) or a run (vetoable-open-run). The sandbox
// opens it, as Vetoable's own card or run - a badge, an audit entry or "How the assistant got here" never does nothing.

/** A $15.00 refund on order 10249 itself, through the assistant for Priya (break-it "Priya approves her own"). */
async function smallRefund(page: Page) {
  await page.getByRole('button', { name: 'Priya approves her own' }).click();
  await page.getByRole('button', { name: 'First, let the assistant propose a small refund' }).click();
  await expect(page.getByRole('button', { name: /Approve \(try it\)/ })).toBeVisible();
}

async function officeSection(page: Page, section: string) {
  const menu = page.locator('.office-menu');
  if (await menu.isVisible()) await menu.click(); // a phone: the ☰ menu
  await page.getByRole('navigation', { name: 'Back office' }).getByRole('button', { name: section, exact: true }).click();
}

test('the badge on an order and an audit entry open their change; Close puts it away', async ({ page }, info) => {
  const errors = watchErrors(page);
  await openFreePlay(page);
  await smallRefund(page);

  // Priya's Orders: the record badge says a change waits; pressing it opens that change.
  await page.getByRole('tab', { name: 'Back office (Priya)' }).click();
  await officeSection(page, 'Orders');
  const badge = page.locator('vetoable-record-badge').getByRole('button', { name: /waits/ }).first();
  await expect(badge).toBeVisible();
  await badge.click();
  const opened = page.getByRole('region', { name: 'Opened change' });
  await expect(opened.locator('vetoable-change')).toContainText(/Refund \$?15\.00/);
  await expectNoSideScroll(page);
  await shot(page, info, 'open-badge');
  await opened.getByRole('button', { name: 'Close' }).click();
  await expect(opened).toHaveCount(0);

  // Nora's audit log: an entry's change opens too.
  await page.getByRole('tab', { name: 'Approvals (Nora)' }).click();
  const audit = page.locator('vetoable-audit');
  const link = audit.getByRole('button', { name: 'Open the suggestion' }).first();
  await expect(link).toBeVisible();
  await link.click();
  await expect(page.getByRole('region', { name: 'Opened change' }).locator('vetoable-change')).toContainText(/Refund \$?15\.00/);
  await shot(page, info, 'open-audit');
  expect(errors).toEqual([]);
});

test('the opened card’s "How the assistant got here" opens the run', async ({ page }) => {
  await openFreePlay(page);
  await smallRefund(page);
  // Priya may see the assistant's run: her opened change links to it, and the link opens it in place.
  await page.getByRole('tab', { name: 'Back office (Priya)' }).click();
  await officeSection(page, 'Orders');
  await page.locator('vetoable-record-badge').getByRole('button', { name: /waits/ }).first().click();
  const card = page.getByRole('region', { name: 'Opened change' }).locator('vetoable-change');
  // It is under More details now (product map §3): open them first.
  await card.getByText('More details').first().click();
  const how = card.getByRole('button', { name: 'How the assistant got here' });
  await expect(how).toBeVisible();
  await how.click();
  const run = page.getByRole('region', { name: 'Opened assistant run' }).locator('vetoable-agent-run');
  await expect(run).toContainText('refunds_issue');
  await expect(page.getByRole('region', { name: 'Opened change' })).toHaveCount(0);
});

test('"What the assistant can see" draws for Priya without a refused request in the console (QA pass 6, P17: the window reads meta.can.administer first)', async ({ page }) => {
  const errors = watchErrors(page);
  const refused: string[] = [];
  page.on('response', (r) => { if (r.status() >= 400 && new URL(r.url()).pathname.startsWith('/vetoable/')) refused.push(`${r.status()} ${new URL(r.url()).pathname}`); });
  await openFreePlay(page);
  await page.getByRole('tab', { name: 'Back office (Priya)' }).click();
  await officeSection(page, 'What the assistant can see');
  await expect(page.locator('vetoable-agents')).toContainText('refunds_issue');
  await expect(page.locator('vetoable-agents')).toContainText('***');
  expect(refused).toEqual([]);
  expect(errors).toEqual([]);
});
