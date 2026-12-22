// The eShop trial: <vetoable-root base-url> around the tags, the module loaded after the markup, threw "resolveClient is
// not a function" (the windows were defined, and connected, before the root). Each order runs in a fresh page (an
// iframe has its own element registry): no error, the root is a root, the windows use its base-url.
import { afterEach, describe, expect, it } from 'vitest';

const MODULE = new URL('../src/index.ts', import.meta.url).href;
const MARKUP = `<vetoable-root base-url="/trial/vetoable"><vetoable-change change-id="3f2b8c1e-6a4d-4e2f-9b1a-7c5d2e8f0a11"></vetoable-change><vetoable-inbox></vetoable-inbox></vetoable-root>`;

afterEach(() => {
  document.body.replaceChildren();
});

async function page(body: string): Promise<Window & { __errors: string[]; __asked: string[] }> {
  const frame = document.createElement('iframe');
  // Errors and requests are recorded before anything else runs; requests answer 404 (no server here).
  frame.srcdoc = `<!doctype html><script>
      window.__errors = []; window.__asked = [];
      addEventListener('error', (e) => __errors.push(String(e.message)));
      addEventListener('unhandledrejection', (e) => __errors.push(String(e.reason && e.reason.message || e.reason)));
      const f = fetch; window.fetch = (i, o) => { __asked.push(String(i)); return Promise.resolve(new Response('{}', { status: 404, headers: { 'Content-Type': 'application/problem+json' } })); };
    </script>${body}`;
  document.body.append(frame);
  await new Promise((r) => frame.addEventListener('load', r, { once: true }));
  const win = frame.contentWindow as Window & { __errors: string[]; __asked: string[] };
  await expect.poll(() => !!win.customElements.get('vetoable-change') && !!win.document.querySelector('vetoable-change')!.shadowRoot, { timeout: 5000 }).toBe(true);
  await new Promise((r) => setTimeout(r, 100));
  return win;
}

describe('the module and <vetoable-root>, in either order', () => {
  it.each([
    ['the module after the markup (eShop)', `${MARKUP}<script type="module" src="${MODULE}"></script>`],
    ['the module before the markup', `<script type="module" src="${MODULE}"></script>${MARKUP}`],
  ])('%s: no error, the root is upgraded, the windows ask its base-url', async (_, body) => {
    const win = await page(body);
    expect(win.__errors.filter((e) => /resolveClient|is not a function/.test(e))).toEqual([]);
    const root = win.document.querySelector('vetoable-root') as unknown as { resolveClient?: unknown };
    expect(typeof root.resolveClient).toBe('function');
    expect(win.__asked.length).toBeGreaterThan(0);
    expect(win.__asked.every((u) => new URL(u, location.href).pathname.startsWith('/trial/vetoable/'))).toBe(true);
  });
});
