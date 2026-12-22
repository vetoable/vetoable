import { defineConfig, devices } from '@playwright/test';

// E2E against the built app in mock mode (?mock=1), with the Chromium build
// Playwright already has in ~/Library/Caches/ms-playwright.
// CI and a local run use different ports, so a local run can never hold CI's port on the shared Mac (E2E_PORT overrides).
const PORT = Number(process.env.E2E_PORT ?? (process.env.CI ? 4274 : 4174));
// E2E_LIVE=1: against a real sandbox host at VITE_PROXY_TARGET (default http://localhost:5080), laptop-light only,
// one worker (the host limits new sandboxes per minute and address).
// E2E_BASE_URL=http://127.0.0.1:8090: against a running image as it is (its own SPA and API, no Vite at all) - CI starts
// the built Docker image and points here (review A4). Live mode too.
const BASE = process.env.E2E_BASE_URL;
const LIVE = !!process.env.E2E_LIVE || !!BASE;
export default defineConfig({
  testDir: 'e2e',
  // Budgets are for a busy shared runner (other jobs on the same machine), not for an idle laptop: the
  // longest test (the whole story) is ~40 s idle and went past 60 s when the machine was loaded. A wait that is a timer chain
  // in the app has its own budget (helpers.ts AUTO_ADVANCE); no assertion sets a timeout tighter than these defaults.
  timeout: 90_000,
  expect: { timeout: 15_000 },
  fullyParallel: true,
  // E2E_WORKERS: fewer on a shared machine; CI without it (GitHub-hosted, 2 cores) runs 2, a laptop 4.
  workers: LIVE ? 1 : Number(process.env.E2E_WORKERS || (process.env.CI ? 2 : 4)),
  // One retry in CI only, and never silent: the 'list' reporter prints "N flaky" with each retried test's name in the
  // summary, and the GitHub reporter annotates the run. A test that fails twice is red.
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['github']] : [['list']],
  outputDir: 'test-results',
  use: { baseURL: BASE ?? `http://127.0.0.1:${PORT}`, trace: 'retain-on-failure', actionTimeout: 15_000, navigationTimeout: 30_000 },
  webServer: BASE ? undefined : {
    command: `npx vite build && npx vite preview --host 127.0.0.1 --port ${PORT} --strictPort`,
    // Mock mode exists only in builds that allow it: the mock run builds with VITE_ALLOW_MOCK=1, the live run without.
    env: { VITE_PROXY_TARGET: process.env.VITE_PROXY_TARGET ?? 'http://localhost:5080', VITE_ALLOW_MOCK: LIVE ? '' : '1' },
    url: `http://127.0.0.1:${PORT}`,
    reuseExistingServer: false,
    timeout: 120_000,
  },
  projects: LIVE
    ? [
        { name: 'live-laptop-light', use: { viewport: { width: 1366, height: 768 }, colorScheme: 'light' } },
        // The story and who reads the email's recipient at phone size against the real host too (review §7); other break-it scenes stay laptop-only.
        { name: 'live-phone-dark', testMatch: /story|recipient|tabs/, use: { ...devices['Pixel 7'], viewport: { width: 360, height: 780 }, colorScheme: 'dark' } },
      ]
    : [
    { name: 'laptop-light', use: { viewport: { width: 1366, height: 768 }, colorScheme: 'light' } },
    { name: 'laptop-dark', testIgnore: /breakit/, use: { viewport: { width: 1366, height: 768 }, colorScheme: 'dark' } },
    { name: 'phone-light', testIgnore: /breakit/, use: { ...devices['Pixel 7'], colorScheme: 'light' } },
    { name: 'phone-dark', use: { ...devices['Pixel 7'], viewport: { width: 360, height: 780 }, colorScheme: 'dark' } },
      ],
});
