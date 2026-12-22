import { expect, type Locator, type Page, type TestInfo } from '@playwright/test';

/** E2E_LIVE=1 runs against a real sandbox host (vite preview proxies /sandbox and /vetoable to VITE_PROXY_TARGET). */
export const LIVE = !!process.env.E2E_LIVE || !!process.env.E2E_BASE_URL;
export function url(path: string): string {
  if (LIVE) return path;
  return path + (path.includes('?') ? '&' : '?') + 'mock=1';
}

export const FORBIDDEN = ['{{', 'agent:', 'refunds.', 'branch', 'merge', 'commit', 'pull request', 'changeset'];

/** Console errors and page errors collected for the whole test. */
export function watchErrors(page: Page): string[] {
  const errors: string[] = [];
  page.on('console', (m) => m.type() === 'error' && errors.push(m.text()));
  page.on('pageerror', (e) => errors.push(String(e)));
  return errors;
}

/** No forbidden words in visible UI text (code blocks are allowed to show real source). */
export async function expectCleanText(page: Page) {
  const text = await page.evaluate(() => {
    const clone = document.body.cloneNode(true) as HTMLElement;
    clone.querySelectorAll('figure.code, .codepanel, pre.raw').forEach((n) => n.remove());
    return clone.innerText.toLowerCase();
  });
  for (const w of FORBIDDEN) expect(text, `UI text contains "${w}"`).not.toContain(w);
}

export async function expectNoSideScroll(page: Page) {
  const { sw, w } = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, w: window.innerWidth }));
  expect(sw, 'page scrolls sideways').toBeLessThanOrEqual(w);
}

/** Every visible assistant entry carries the AI mark. */
export async function expectAiMarks(page: Page) {
  for (const row of await page.locator('.hist-assistant').all()) await expect(row.locator('.ai-badge')).toBeVisible();
  for (const msg of await page.locator('.msg-ai').all()) await expect(msg).toHaveClass(/msg-ai/);
}

export async function shot(page: Page, info: TestInfo, name: string) {
  await page.waitForTimeout(450); // let entrance animations settle
  await page.screenshot({ path: `e2e-screens/${info.project.name}-${name}.png`, fullPage: true });
}

export const sceneLabel = (page: Page) => page.locator('.progress-label');

/**
 * Scenes 1 and 4 move on by themselves (Story.tsx AUTO_NEXT_MS), so waiting for the next label is waiting for a timer chain:
 * typing (2.4 s) + the mock's latency + the reply + 4-5 s of quiet, each step slower when the runner is busy. The label is
 * the only signal the app gives (a click would stop the auto-advance and make the test about something else), so these
 * waits get a budget for the whole chain instead of the per-assertion default.
 */
export const AUTO_ADVANCE = { timeout: 30_000 };

/**
 * Free play. ?scene links exist only in dev and test builds (the mock run); against the real image the visitor's way is
 * the one to take: the start page, then "Skip to free play" before the scene-1 message is typed.
 */
/**
 * A slow phone or a slow CI runner, on demand: E2E_CPU_THROTTLE=6 slows this page's CPU 6x (Chromium, through CDP).
 * Used to make the multi-tab tests deterministic, not only fast on a fast machine.
 */
export async function maybeThrottle(page: Page) {
  const rate = Number(process.env.E2E_CPU_THROTTLE ?? 0);
  if (rate > 1) await (await page.context().newCDPSession(page)).send('Emulation.setCPUThrottlingRate', { rate });
}

export async function openFreePlay(page: Page) {
  await maybeThrottle(page);
  if (LIVE) {
    await page.goto(url('/'));
    await page.getByRole('button', { name: 'Skip to free play ›' }).click();
  } else await page.goto(url('/?scene=free'));
  await expect(page.getByRole('heading', { name: 'Try to break it' })).toBeVisible();
}

/** The sandbox's state, read as the page reads it. */
export async function serverState(page: Page): Promise<{ feed: { kind: string; text?: string }[]; history: { text: string }[]; changesets: { status: string }[] }> {
  return page.evaluate(async () => (await fetch('/sandbox/state', { cache: 'no-store' })).json());
}

/**
 * Presses a decision button in an inbox as a person would. On a wide window the chosen change's card is beside the list; on
 * a phone the list comes first and the card opens when its row is tapped (drill-in, with Back) - so tap the row first.
 */
export async function decideInInbox(inbox: Locator, button: string, row?: RegExp) {
  const press = inbox.getByRole('button', { name: button, exact: true });
  if (!(await press.isVisible().catch(() => false))) {
    const item = inbox.locator('button.item');
    await (row ? item.filter({ hasText: row }) : item).first().click();
  }
  await press.click();
}
