// ADR 0026 point 6: the card says which added instructions its suggestion was made with (source, id, version - never the text). A console
// extension fills a small slot for its own source; with none, More details says it neutrally. A package patches no core window.
import { afterEach, describe, expect, it } from 'vitest';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, ID, json, mount, text, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';

const ALL = { changes: true, records: true, audit: true, agentRuns: true, agents: true, chat: true, events: false };
const REFS = [
  { source: 'lessons', id: 'l1', version: 2 },
  { source: 'lessons', id: 'l2', version: 1 },
  { source: 'other', id: 'o9', version: 1 },
];

const moduleFor = (tag: string) =>
  URL.createObjectURL(
    new Blob(
      [`customElements.define('${tag}', class extends HTMLElement { connectedCallback() { this.textContent = 'Used ' + (this.refs?.length ?? 0) + ' lessons in ' + this.getAttribute('change-id'); } });`],
      { type: 'text/javascript' },
    ),
  );

const open = (extensions: unknown[], instructions: unknown[] = REFS) =>
  mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [wireChange({ instructions } as never)], {
    wrap: (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) => (new URL(String(i), location.href).pathname === '/vetoable/meta' ? json(meta({ features: ALL, extensions })) : inner(i, init))) as typeof fetch,
  });

afterEach(() => document.body.replaceChildren());

describe('<vetoable-change>: added instructions', () => {
  it('shows the element of the extension that says it for its own source, with the refs, and says the other source neutrally', async () => {
    const script = moduleFor('lessons-used');
    const { el } = await open([{ id: 'lessons', title: 'Lessons', group: 'main', script, element: 'lessons-page', right: null, cardSource: 'lessons', cardElement: 'lessons-used' }]);
    await until(() => $(el, '[part=instructions-slot] lessons-used'));
    expect(text($(el, '[part=instructions-slot] lessons-used')!)).toBe(`Used 2 lessons in ${ID}`); // only the refs of its own source
    const details = $(el, '[part=more]') as HTMLDetailsElement;
    expect(text(details.querySelector('[part=instructions]')!)).toBe('Made with 1 added instruction (other).'); // the source it has no extension for; no ids, no text
  });

  it('with no extension installed says one neutral line in More details and nothing in the card', async () => {
    const { el } = await open([]);
    await until(() => $(el, '[part=more]'));
    expect($(el, '[part=instructions-slot]')).toBeNull();
    expect(text($(el, '[part=more] [part=instructions]')!)).toBe('Made with 3 added instructions (lessons, other).');
    expect(text($(el, '[part=more]')!)).not.toContain('l1');
  });

  it('shows nothing about instructions on a suggestion made without any', async () => {
    const { el } = await open([], []);
    await until(() => $(el, '[part=title]'));
    expect($(el, '[part=instructions]')).toBeNull();
    expect($(el, '[part=instructions-slot]')).toBeNull();
  });
});
