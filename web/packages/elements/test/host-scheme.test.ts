// The windows take the host page's colour scheme, not the OS's (the eShop trial: a light shop on a Mac in dark mode got
// dark cards). The OS is set to dark here; a page that declares nothing stays light, a dark page is dark, a page that
// follows the OS itself ("light dark") follows it, and theme="..." on a window still decides for that window.
import { afterAll, afterEach, beforeAll, describe, expect, it } from 'vitest';
import { cdp } from 'vitest/browser';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, ID, mount, until, wireChange } from './helpers.js';

/** Chromium's DevTools protocol, to set the OS colour scheme the page sees (the provider types it loosely). */
const devtools = () => cdp() as unknown as { send(method: string, params: unknown): Promise<unknown> };
const LIGHT = 'rgb(255, 255, 255)';
const DARK = 'rgb(25, 27, 30)';

beforeAll(async () => {
  await devtools().send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: 'dark' }] });
});
afterAll(async () => {
  await devtools().send('Emulation.setEmulatedMedia', { features: [] });
});
afterEach(() => {
  document.body.replaceChildren();
  document.documentElement.style.colorScheme = '';
});

async function cardIn(scheme: string | null, attrs = '') {
  if (scheme) document.documentElement.style.colorScheme = scheme;
  const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}" ${attrs}></vetoable-change>`, [wireChange()]);
  await until(() => $(el, '.card'));
  return getComputedStyle($(el, '.card')!).backgroundColor;
}

describe("the host's colour scheme, on a dark OS", () => {
  it('the OS really is dark here', () => {
    expect(matchMedia('(prefers-color-scheme: dark)').matches).toBe(true);
  });

  it('a page that declares nothing: light', async () => {
    expect(await cardIn(null)).toBe(LIGHT);
  });

  it('a light page: light', async () => {
    expect(await cardIn('light')).toBe(LIGHT);
  });

  it('a dark page: dark', async () => {
    expect(await cardIn('dark')).toBe(DARK);
  });

  it('a page that follows the OS ("light dark"): the OS, dark here', async () => {
    expect(await cardIn('light dark')).toBe(DARK);
  });

  it('theme="dark" on a light page, theme="light" on a dark one: the window decides', async () => {
    expect(await cardIn('light', 'theme="dark"')).toBe(DARK);
    document.body.replaceChildren();
    expect(await cardIn('dark', 'theme="light"')).toBe(LIGHT);
  });
});
