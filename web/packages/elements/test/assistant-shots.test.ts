// Screenshots of <vetoable-assistant> over a host page: open, at 1280 and 390, light and dark; and the launcher with its
// dot. Skipped unless VITE_SHOTS names a folder.
import { afterEach, describe, it } from 'vitest';
import { page, userEvent } from 'vitest/browser';
import { $, ID, json, mount, until, wireChange } from './helpers.js';
import { CONV, message, meta, part } from '../../client/test/chat-fixtures.js';

const DIR = (import.meta.env as Record<string, string | undefined>).VITE_SHOTS;
const PRIYA = { id: 'priya', name: 'Priya', kind: 'person', staff: true };

const restock = () =>
  wireChange({
    authorName: 'Priya',
    authorAgent: 'Catalog assistant',
    canApprove: false,
    canWithdraw: true,
    approverNames: ['Nora', 'Marcus'],
    actionLabel: 'Restock',
    title: 'Restock · Adventurer GPS Watch · #99',
    summary: 'Only 3 left; the weekend order is due',
    changes: [{ entity: 'CatalogItem', key: '99', displayName: 'Adventurer GPS Watch', kind: 'Modified', fields: [{ field: 'Stock', before: '100', after: '200', type: 'number' }] }],
    effects: [{ kind: 'eshop.publish-events', text: 'Tell the other services about the new stock' }],
  } as never);

const history = {
  items: [
    message('m1', 'me', [part('text', { text: 'Top up the GPS watch, we are almost out' })]),
    message('a1', 'assistant', [
      part('step', { name: 'query', summary: 'CatalogItem' }),
      part('text', { text: 'The Adventurer GPS Watch has 100 in stock. I suggested raising it to 200; Nora or Marcus will decide.' }),
      part('change-ref', { changeSetId: ID }),
    ]),
  ],
  next: null,
};

function server(inner: typeof fetch) {
  return (async (i: RequestInfo | URL, init?: RequestInit) => {
    const p = new URL(String(i), location.href).pathname;
    if (p === '/vetoable/meta') return json(meta({ me: PRIYA, features: { changes: true, chat: true } }));
    if (p === '/vetoable/agents/chat/conversations') return json({ items: [{ id: CONV }] });
    if (p.endsWith('/messages')) return json(history);
    return inner(i, init);
  }) as typeof fetch;
}

const HOST = `<main style="padding:32px;font:16px system-ui;max-width:900px"><h1>AdventureWorks · Catalog</h1>
  <p>Adventurer GPS Watch — $199.99 — 100 in stock</p><p>Rugged watch with GPS and a two-week battery.</p></main>`;

afterEach(() => {
  document.body.replaceChildren();
  localStorage.clear();
});

describe.skipIf(!DIR)('the assistant in the app (screenshots)', () => {
  for (const [w, h] of [
    [1280, 860],
    [390, 844],
  ] as const)
    for (const theme of ['light', 'dark'])
      for (const mode of ['host-blend', 'brand'] as const)
      it(`polish ${mode} ${w} ${theme}`, async () => {
        await page.viewport(w, h);
        document.documentElement.style.colorScheme = theme;
        // host-blend: the host's own font and colours; brand: the --vt-* tokens the sandbox sets.
        document.body.style.font = mode === 'brand' ? '15px/1.5 Archivo, system-ui, sans-serif' : '16px/1.5 "Avenir Next", "Segoe UI", system-ui, sans-serif';
        if (mode === 'brand') {
          document.body.style.setProperty('--vt-font', 'Archivo, system-ui, sans-serif');
          document.body.style.setProperty('--vt-font-voice', 'Georgia, serif');
          document.body.style.setProperty('--vt-accent', theme === 'dark' ? '#ff6bbd' : '#b0106a');
        }
        document.body.style.background = theme === 'dark' ? '#111' : '#fff';
        document.body.style.color = theme === 'dark' ? '#eee' : '#111';
        const { el } = await mount<HTMLElement>(`${HOST}<vetoable-assistant theme="${theme}" console-path="/vetoable"></vetoable-assistant>`, [restock()], { wrap: server, width: w });
        const a = el.localName === 'vetoable-assistant' ? el : document.querySelector('vetoable-assistant')!;
        await until(() => $(a, '[part=launcher]'), 4000);
        await userEvent.click($(a, '[part=launcher]')!);
        await until(() => {
          const chat = $(a, 'vetoable-chat');
          const card = chat && $(chat, 'vetoable-change');
          return card && $(card, '[part=status-sentence]');
        }, 4000);
        await new Promise((r) => setTimeout(r, 200));
        await page.screenshot({ path: `${DIR}/polish-${mode}-${w}-${theme}.png`, element: document.body });
        document.documentElement.style.colorScheme = '';
        document.body.removeAttribute('style');
      });
});
