// A screenshot of <vetoable-bell> in a plain back-office header, closed and open. Skipped unless VITE_SHOTS names a folder.
import { afterEach, describe, it } from 'vitest';
import { page, userEvent } from 'vitest/browser';
import { $, json, mount, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';

const DIR = (import.meta.env as Record<string, string | undefined>).VITE_SHOTS;

afterEach(() => {
  document.body.replaceChildren();
  document.body.removeAttribute('style');
});

describe.skipIf(!DIR)('the bell in a header (screenshot)', () => {
  it('closed and open', async () => {
    await page.viewport(900, 420);
    document.body.style.cssText = 'margin:0;font:16px/1.5 system-ui,sans-serif;color:#1f2328;background:#fff';
    const changes = Array.from({ length: 3 }, (_, i) =>
      wireChange({ id: `00000000-0000-4000-8000-00000000000${i}`, title: ['Refund $49.90 · Order 10249', 'Restock · Catalog item 1', 'Raise credit limit · ALFKI'][i]! }),
    );
    const wrap = (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) =>
        new URL(String(i), location.href).pathname === '/vetoable/meta' ? json(meta()) : inner(i, init)) as typeof fetch;
    const { el, box } = await mount<HTMLElement>('<vetoable-bell></vetoable-bell>', changes, { wrap, width: 868 });
    box.style.cssText = 'display:flex;align-items:center;justify-content:space-between;padding:10px 16px;border-bottom:1px solid #e5e7eb';
    const brand = document.createElement('strong');
    brand.textContent = 'Northwind back office';
    box.prepend(brand);
    await until(() => $(el, '[part=count]'), 4000);
    await page.screenshot({ path: `${DIR}/bell-closed.png`, element: document.body });
    await userEvent.click($(el, '[part=bell]')!);
    await until(() => $(el, '[part=popover]'));
    await new Promise((r) => setTimeout(r, 100));
    await page.screenshot({ path: `${DIR}/bell-open.png`, element: document.body });
  });
});
