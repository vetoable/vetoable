// ADR 0026 point 10: a section a package adds to the console - /meta lists it (the server leaves out what this person lacks the right
// for), the console imports its module once, from this origin only, and shows its custom element. No core window is touched.
import { afterEach, describe, expect, it } from 'vitest';
import type { VetoableConsole } from '../src/console/vetoable-console.js';
import { $, $$, json, mount, text, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';

const ALL = { changes: true, records: true, audit: true, agentRuns: true, agents: true, chat: true, events: false };
const moduleFor = (tag: string) =>
  URL.createObjectURL(
    new Blob([`customElements.define('${tag}', class extends HTMLElement { connectedCallback() { this.textContent = 'Lessons page'; } });`], { type: 'text/javascript' }),
  );

const open = (m: unknown, attrs = '') =>
  mount<VetoableConsole>(`<vetoable-console ${attrs}></vetoable-console>`, [wireChange()], {
    wrap: (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) => (new URL(String(i), location.href).pathname === '/vetoable/meta' ? json(m) : inner(i, init))) as typeof fetch,
  });

afterEach(() => {
  document.body.replaceChildren();
  history.replaceState(null, '', location.pathname + location.search);
});

describe('<vetoable-console>: sections from packages', () => {
  it('lists a package section in the nav and opens it on its route', async () => {
    const script = moduleFor('lessons-page');
    const { el } = await open(meta({ features: ALL, extensions: [{ id: 'lessons', title: 'Lessons', group: 'main', script, element: 'lessons-page', right: 'lessons.manage', cardSource: null, cardElement: null }] }));
    await until(() => $$(el, 'nav a').map(text).includes('Lessons'));
    const link = $$(el, 'nav a').find((a) => text(a) === 'Lessons')!;
    expect(link.getAttribute('href')).toBe('#/ext/lessons');
    link.click();
    await until(() => $(el, 'main lessons-page'));
    expect(text($(el, 'main lessons-page')!)).toBe('Lessons page');
    expect($(el, 'main')!.getAttribute('aria-label')).toBe('Lessons');
    expect($(el, 'nav a[aria-current=page]')!.textContent).toContain('Lessons');
  });

  it('opens straight from the address and puts an admin section under the line, telling a viewer its element is read-only', async () => {
    const script = moduleFor('lessons-admin');
    history.replaceState(null, '', '#/ext/lessons');
    const { el } = await open(meta({ features: ALL, extensions: [{ id: 'lessons', title: 'Lessons', group: 'admin', script, element: 'lessons-admin', right: null, cardSource: null, cardElement: null }] }), 'read-only');
    await until(() => $(el, 'main lessons-admin'));
    expect($(el, 'main lessons-admin')!.getAttribute('read-only')).toBe('');
    const items = $$(el, 'nav li').map(text);
    expect(items.indexOf('Admin')).toBeLessThan(items.indexOf('Lessons'));
  });

  it('refuses a module from another site, and says so', async () => {
    history.replaceState(null, '', '#/ext/bad');
    const { el } = await open(meta({ features: ALL, extensions: [{ id: 'bad', title: 'Bad', group: 'main', script: 'https://elsewhere.example/x.js', element: 'bad-page', right: null, cardSource: null, cardElement: null }] }));
    await until(() => $(el, 'main [role=alert]'));
    expect(text($(el, 'main [role=alert]')!)).toBe('This section could not be loaded.');
    expect($(el, 'main bad-page')).toBeNull();
  });

  it('shows nothing extra when /meta lists none', async () => {
    const { el } = await open(meta({ features: ALL }));
    await until(() => $$(el, 'nav a').length > 0);
    expect($$(el, 'nav a').map(text)).not.toContain('Lessons');
  });
});
