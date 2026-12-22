// ADR 0016 §17: the bundle the library ships runs under a strict Content-Security-Policy - script-src 'self' and style-src
// 'self', no inline script, no eval - loaded by one module tag with its sha384 integrity. A page with that policy loads the
// shipped file; its window is defined, draws, and is styled (constructable stylesheets, not blocked by style-src). The
// control - the same page with script-src 'none' - proves the check sees a block.
import { afterEach, describe, expect, it } from 'vitest';
import shippedUrl from '../../../../src/Vetoable.AspNetCore/ui/vetoable-elements.js?url';

afterEach(() => {
  document.body.replaceChildren();
});

async function integrity(url: string): Promise<string> {
  const bytes = await (await fetch(url)).arrayBuffer();
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-384', bytes));
  return 'sha384-' + btoa(String.fromCharCode(...digest));
}

/** A page with this policy and the one script tag; resolves with its window once loaded. */
function page(policy: string, sri: string): Promise<Window> {
  return new Promise((resolve) => {
    const frame = document.createElement('iframe');
    frame.srcdoc = `<!doctype html><html><head>
<meta http-equiv="Content-Security-Policy" content="${policy}">
<script type="module" src="${shippedUrl}" integrity="${sri}" crossorigin="anonymous"></script>
</head><body><vetoable-change></vetoable-change></body></html>`;
    frame.addEventListener('load', () => resolve(frame.contentWindow!));
    document.body.append(frame);
  });
}

async function settle(win: Window, ms = 1500): Promise<Element | null> {
  const until = Date.now() + ms;
  while (Date.now() < until) {
    const el = win.document.querySelector('vetoable-change');
    if (el?.shadowRoot?.querySelector('.card')) return el;
    await new Promise((r) => setTimeout(r, 25));
  }
  return null;
}

describe('the shipped bundle under a strict CSP', () => {
  it("script-src 'self'; style-src 'self': defined, drawn and styled, with its integrity", async () => {
    const sri = await integrity(shippedUrl);
    const win = await page("default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'", sri);
    const el = await settle(win);
    expect(el, 'the window did not draw under the policy').not.toBeNull();
    expect(win.customElements.get('vetoable-change')).toBeDefined();
    const card = el!.shadowRoot!.querySelector('.card')!;
    expect(card.textContent?.trim()).toBe('No suggestion to show.');
    expect(win.getComputedStyle(card).borderTopLeftRadius).toBe('18px'); // its stylesheet applies
    expect(el!.shadowRoot!.adoptedStyleSheets.length).toBeGreaterThan(0);
  });

  it("the control: script-src 'none' blocks it, so the check above would see a block", async () => {
    const win = await page("default-src 'none'; script-src 'none'; style-src 'self'", await integrity(shippedUrl));
    expect(await settle(win, 500)).toBeNull();
    expect(win.customElements.get('vetoable-change')).toBeUndefined();
  });

  it('a wrong integrity blocks it too (the tag protects the file)', async () => {
    const win = await page("default-src 'none'; script-src 'self'; style-src 'self'", 'sha384-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA');
    expect(await settle(win, 500)).toBeNull();
  });
});
