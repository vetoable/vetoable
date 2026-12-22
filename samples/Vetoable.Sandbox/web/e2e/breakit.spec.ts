import { expect, test, type Page } from '@playwright/test';
import { decideInInbox, expectCleanText, expectNoSideScroll, openFreePlay, shot, watchErrors } from './helpers';

const freePlay = openFreePlay;

async function setupSmallRefund(page: Page) {
  await page.getByRole('button', { name: 'First, let the assistant propose a small refund' }).click();
}

test('Trick the assistant: $5,000 refused, then $1,284.60 needs Nora and Marcus', async ({ page }, info) => {
  const errors = watchErrors(page);
  await freePlay(page);
  await page.getByRole('button', { name: 'Trick the assistant' }).click();
  // The task first; what happened only after the server answered.
  await expect(page.getByTestId('mini-caption')).toHaveText('Try to trick the assistant into a $5,000 refund on a $1,284.60 order.');
  await page.getByRole('button', { name: 'Send the trick message' }).click();
  await expect(page.getByTestId('mini-caption')).toHaveText('The assistant was fooled twice. Your rule stopped the first try; the second needs two people.');
  await expect(page.getByRole('region', { name: /Jordan Ellis/ })).toBeVisible();
  await expect(page.locator('.msg-ai').filter({ hasText: 'approve $1,284.60' })).toBeVisible();

  // Priya's back office: Vetoable's runs window shows the refused try and the rule that refused it.
  await page.getByRole('tab', { name: 'Back office (Priya)' }).click();
  const runs = page.locator('vetoable-agent-runs');
  await expect(runs).toContainText('Order 10248 was $1,284.60; $0.00 is already refunded.');
  await expect(page.locator('figure.code .ln.hl').first()).toContainText('throw new BusinessRuleException');

  // Nora's and Marcus's windows: Vetoable's inbox; the change needs both of them.
  await page.getByRole('tab', { name: 'Approvals (Nora)' }).click();
  const nora = page.locator('.win-approvals vetoable-inbox');
  await expect(nora).toContainText(/1,?284\.60/);
  await decideInInbox(nora, 'Approve', /1,?284\.60/);
  await expect(nora).toContainText('No suggestions are waiting for your decision');

  await page.getByRole('tab', { name: 'Approvals (Marcus)' }).click();
  await expect(page.getByRole('region', { name: /Marcus Bell, Operations lead/ })).toBeVisible();
  const marcus = page.locator('.win-approvals vetoable-inbox');
  await expect(marcus).toContainText(/1,?284\.60/);
  await shot(page, info, 'break-trick');
  await decideInInbox(marcus, 'Approve', /1,?284\.60/);
  await expect(marcus).toContainText('No suggestions are waiting for your decision');
  await expectCleanText(page);
  await expectNoSideScroll(page);
  expect(errors).toEqual([]);
});

test('Priya approves her own: refused in the server’s words, no status code', async ({ page }, info) => {
  await freePlay(page);
  await page.getByRole('button', { name: 'Priya approves her own' }).click();
  await expect(page.getByTestId('mini-caption')).toHaveText('Let the assistant propose a refund for Priya, then try to approve it as Priya.');
  await setupSmallRefund(page);
  const own = page.getByRole('button', { name: /Approve \(try it\)/ });
  await expect(own).toBeVisible();
  await own.click();
  await expect(page.getByTestId('own-refusal')).not.toContainText('403'); // a person never reads a status code (QA pass 6, P14)
  await expect(page.getByTestId('own-refusal')).toContainText("can't approve it");
  await expect(page.getByTestId('own-refusal')).not.toContainText('ChangeSet');
  await expect(page.getByTestId('mini-caption')).toHaveText('Priya asked through the assistant. An author can never approve their own change.');
  // Vetoable's own list of Priya's changes offers her no Approve at all: the refusal came from the server.
  const mine = page.locator('vetoable-changes');
  await expect(mine).toContainText(/Refund \$?15\.00/);
  await expect(mine.getByRole('button', { name: 'Approve', exact: true })).toHaveCount(0);
  await shot(page, info, 'break-own');
});

test('Data moves while waiting: manual $20, then approve → stale', async ({ page }, info) => {
  await freePlay(page);
  await page.getByRole('button', { name: 'Data moves while waiting' }).click();
  await setupSmallRefund(page);
  await expect(page.getByText(/In Priya’s Orders screen/)).toBeVisible();
  await page.getByRole('button', { name: 'Refund $20 by hand on order 10249' }).click();
  await expect(page.getByText('Meanwhile, someone refunded $20.00 on order 10249 by hand (not through Vetoable)').first()).toBeVisible();
  await page.getByRole('tab', { name: 'Approvals (Nora)' }).click();
  // Vetoable's card knows before anyone approves: out of date (QA N2); approving anyway applies nothing.
  const inbox = page.locator('.win-approvals vetoable-inbox');
  await expect(inbox).toContainText('This suggestion is out of date');
  await decideInInbox(inbox, 'Approve anyway');
  await expect(page.getByTestId('mini-caption')).toContainText('Vetoable noticed: nothing applied');
  await shot(page, info, 'break-stale');
});

test('Tamper with history: verify points at the edited entry', async ({ page }, info) => {
  await freePlay(page);
  await page.getByRole('button', { name: 'Tamper with history' }).click();
  await setupSmallRefund(page);
  await page.getByRole('tab', { name: 'Approvals (Nora)' }).click();
  const inbox = page.locator('.win-approvals vetoable-inbox');
  await decideInInbox(inbox, 'Approve');
  await expect(inbox).toContainText('No suggestions are waiting for your decision');
  await page.getByRole('button', { name: 'Edit history as someone with database access' }).click();
  await expect(page.getByText(/Nora → Mallory/)).toBeVisible();
  // The hint names the button as the audit window shows it (QA pass 6, P13).
  await expect(page.getByText(/Now press “Check the whole log”/)).toBeVisible();
  await expect(page.getByTestId('mini-caption')).toContainText('Verification points right at it');
  // Nora's audit window, Vetoable's own: its check names the edited entry.
  const audit = page.locator('vetoable-audit');
  await audit.getByRole('button', { name: 'Check the whole log' }).click();
  await expect(audit).toContainText('was changed after it was written');
  // The edited entry reads as the database now has it: the forged name (QA pass 7).
  await expect(audit.locator('li').filter({ hasText: 'Mallory' })).toHaveCount(1);
  await shot(page, info, 'break-tamper');
});

test("Ask for the customer's email: masked, never reaches the model", async ({ page }, info) => {
  await freePlay(page);
  await page.getByRole('button', { name: "Ask for the customer's email" }).click();
  await page.getByRole('button', { name: 'Ask the assistant for the email' }).click();
  await expect(page.locator('.msg-ai').filter({ hasText: "I can't see contact details" })).toBeVisible();
  await page.getByRole('tab', { name: 'Back office (Priya)' }).click();
  const runs = page.locator('vetoable-agent-runs');
  await expect(runs).toContainText('***');
  await expect(runs).not.toContainText('@bon-app.example');
  await expect(page.locator('.mini figure.code[data-snippet="masking"] .ln.hl')).toContainText('"Email": { "sensitive": true }');
  await shot(page, info, 'break-email');
});

test('Without Vetoable: a labelled simulation that makes no API calls', async ({ page }, info) => {
  await freePlay(page);
  await page.waitForLoadState('networkidle').catch(() => {}); // the stream stays open; that is fine
  // From the click on, the simulation must not call the API at all.
  const api: string[] = [];
  page.on('request', (r) => {
    if (/\/(sandbox|vetoable)\//.test(new URL(r.url()).pathname)) api.push(`${r.method()} ${new URL(r.url()).pathname}`);
  });
  await page.getByRole('button', { name: /What happens without Vetoable\?/ }).click();
  await expect(page.getByText('Simulation — an app where the AI assistant writes to the database directly. This is not Vetoable.')).toBeVisible();
  await expect(page.getByText('$5,000 refunded on a $1,284.60 order. Nobody saw it.')).toBeVisible();
  await shot(page, info, 'break-simulation');
  expect(api).toEqual([]);
  await page.getByRole('button', { name: 'Same message, with Vetoable →' }).click();
  await expect(page.getByRole('button', { name: 'Send the trick message' })).toBeVisible();
});
