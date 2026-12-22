// Screenshots of the recommended approvals page - one <vetoable-inbox> - inside a plain host page (the system font, no
// brand) and inside a branded one (the sandbox's fonts and accent), at 1280 light and 390 phone. Skipped unless
// VITE_SHOTS names a folder (npm run shots).
import { afterEach, describe, it } from 'vitest';
import { page, userEvent } from 'vitest/browser';
import { $, $$, mount, until, wireChange } from './helpers.js';

const DIR = (import.meta.env as Record<string, string | undefined>).VITE_SHOTS;

const HOSTS = {
  plain: 'font: 16px/1.5 system-ui, -apple-system, "Segoe UI", sans-serif; color: #1f2328; background: #ffffff',
  brand: 'font: 16px/1.5 system-ui, sans-serif; background: #ffffff; --vt-font: Archivo, system-ui, sans-serif; --vt-font-voice: "Vetoable Serif", Georgia, serif; --vt-accent: #b0106a',
} as const;

afterEach(() => {
  document.body.replaceChildren();
  document.body.removeAttribute('style');
});

const changes = () => [
  wireChange(),
  wireChange({ id: '9a7e1d2c-3b4f-4a5e-8d6c-1f2e3a4b5c66', title: 'Restock · Catalog item 1', requiredApprovals: 2, createdAtUtc: '2026-12-09T09:00:00Z' }),
];

describe.skipIf(!DIR)('the one-tag approvals page in a host (screenshots)', () => {
  for (const [host, style] of Object.entries(HOSTS)) {
    for (const [w, h] of [
      [1280, 900],
      [390, 844],
    ] as const) {
      it(`${host} ${w}`, async () => {
        await page.viewport(w, h);
        document.body.style.cssText = `margin:0;padding:24px 16px;${style}`;
        const header = document.createElement('h1');
        header.textContent = 'Catalog approvals';
        header.style.cssText = 'margin: 0 0 16px; font-size: 28px';
        document.body.append(header);
        const { el } = await mount<HTMLElement>('<vetoable-inbox></vetoable-inbox>', changes(), { width: w - 32 });
        await until(() => $$(el, '[part=item]').length === 2, 4000);
        if (w < 600) {
          await page.screenshot({ path: `${DIR}/host-${host}-${w}-list.png`, element: document.body });
          await userEvent.click($$(el, '[part=item]')[0]!);
        }
        await until(() => $(el, 'vetoable-change') && $($(el, 'vetoable-change')!, '[part=actions]'), 4000);
        await new Promise((r) => setTimeout(r, 150));
        await page.screenshot({ path: `${DIR}/host-${host}-${w}.png`, element: document.body });
      });
    }
  }
});
