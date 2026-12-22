// <vetoable-bell> (ADR 0016 §21): the count of what waits for this person, live; the popover with the latest five and
// "All approvals"; keyboard and focus; nothing for non-staff or when changes are not mapped.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableBell } from '../src/bell/vetoable-bell.js';
import { $, $$, a11y, json, mount, text, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

const waiting = (n: number) => Array.from({ length: n }, (_, i) => wireChange({ id: `00000000-0000-4000-8000-${String(i).padStart(12, '0')}`, title: `Refund ${i + 1}` }));
const asked: URL[] = [];
const withMeta = (m: unknown) => (inner: typeof fetch) =>
  (async (i: RequestInfo | URL, init?: RequestInit) => {
    const u = new URL(String(i), location.href);
    asked.push(u);
    if (u.pathname === '/vetoable/meta') return json(m);
    return inner(i, init);
  }) as typeof fetch;

const bell = (changes: ReturnType<typeof wireChange>[], m: unknown = meta(), attrs = '') =>
  mount<VetoableBell>(`<vetoable-bell ${attrs}></vetoable-bell>`, changes, { wrap: withMeta(m) });
const button = (el: Element) => $(el, '[part=bell]') as HTMLButtonElement;

describe('<vetoable-bell>', () => {
  it('the count of what waits for me, said in its label; "9+" past nine; no number at zero', async () => {
    const { el } = await bell(waiting(3));
    await until(() => text($(el, '[part=count]')) === '3');
    expect(button(el).getAttribute('aria-label')).toBe('3 suggestions wait for you');
    expect(asked.find((u) => u.pathname === '/vetoable/changesets')!.searchParams.get('view')).toBe('waiting-for-me');
    document.body.replaceChildren();
    const { el: many } = await bell(waiting(12));
    await until(() => text($(many, '[part=count]')) === '9+');
    expect(button(many).getAttribute('aria-label')).toBe('9+ suggestions wait for you');
    document.body.replaceChildren();
    const { el: none } = await bell([]);
    await until(() => button(none));
    expect($(none, '[part=count]')).toBeNull();
    expect(button(none).getAttribute('aria-label')).toBe('Nothing waits for you');
  });

  it('live: a new change shows up in the count', async () => {
    const { el, server, client } = await bell(waiting(1));
    await until(() => text($(el, '[part=count]')) === '1');
    server.set(wireChange({ id: '00000000-0000-4000-8000-0000000000aa', title: 'Refund new' }));
    await client.refreshAll(); // what an event or a poll does
    await until(() => text($(el, '[part=count]')) === '2');
  });

  it('nothing for someone who is not staff, or when changes are not mapped', async () => {
    asked.length = 0;
    const { el } = await bell(waiting(2), meta({ me: { id: 'ann', name: 'Ann', kind: 'person', staff: false } }));
    await until(() => el.hasAttribute('hidden'));
    expect(el.shadowRoot!.querySelector('button')).toBeNull();
    expect(asked.some((u) => u.pathname === '/vetoable/changesets')).toBe(false);
    document.body.replaceChildren();
    const { el: off } = await bell(waiting(2), meta({ features: { changes: false } }));
    await until(() => off.hasAttribute('hidden'));
  });

  it('the popover: the latest five, "All approvals" to href; focus in, Escape out and back; a click outside closes', async () => {
    const { el } = await bell(waiting(7), meta(), 'href="/admin/approvals"');
    await until(() => button(el));
    await userEvent.click(button(el));
    await until(() => $(el, '[part=popover]'));
    expect(button(el).getAttribute('aria-expanded')).toBe('true');
    expect($$(el, '[part=bell-item]')).toHaveLength(5);
    expect($(el, '[part=all]')!.getAttribute('href')).toBe('/admin/approvals');
    expect(el.shadowRoot!.activeElement).toBe($$(el, '[part=bell-item]')[0]);
    expect(await a11y(el)).toEqual([]);
    await userEvent.keyboard('{Escape}');
    await until(() => !$(el, '[part=popover]'));
    expect(el.shadowRoot!.activeElement).toBe(button(el));
    await userEvent.click(button(el));
    await until(() => $(el, '[part=popover]'));
    const elsewhere = document.createElement('p');
    elsewhere.textContent = 'page';
    document.body.append(elsewhere);
    await userEvent.click(elsewhere);
    await until(() => !$(el, '[part=popover]'));
  });

  it('a change in it opens as every link to a change does (vetoable-open)', async () => {
    const { el, box } = await bell(waiting(2));
    await until(() => button(el));
    const opened = vi.fn();
    box.addEventListener('vetoable-open', (e) => {
      opened((e as CustomEvent).detail);
      e.preventDefault();
    });
    await userEvent.click(button(el));
    await until(() => $(el, '[part=bell-item]'));
    await userEvent.click($$(el, '[part=bell-item]')[1]!);
    expect(opened).toHaveBeenCalledWith({ changeId: '00000000-0000-4000-8000-000000000001' });
    expect($(el, '[part=popover]')).toBeNull();
  });

  it('the default "All approvals" is the console', async () => {
    const { el } = await bell(waiting(1));
    await until(() => button(el));
    await userEvent.click(button(el));
    await until(() => $(el, '[part=all]'));
    expect($(el, '[part=all]')!.getAttribute('href')).toBe('/vetoable');
  });
  it('/meta failing (not a server without it) hides the bell; a server without /meta (404) still shows it', async () => {
    asked.length = 0;
    const failing = (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) => {
        const u = new URL(String(i), location.href);
        asked.push(u);
        return u.pathname === '/vetoable/meta' ? json({ title: 'down', status: 503, code: 'unavailable' }, { status: 503 }) : inner(i, init);
      }) as typeof fetch;
    const { el } = await mount<VetoableBell>('<vetoable-bell></vetoable-bell>', waiting(2), { wrap: failing });
    await until(() => el.hasAttribute('hidden'));
    expect(el.shadowRoot!.querySelector('button')).toBeNull();
    expect(asked.some((u) => u.pathname === '/vetoable/changesets')).toBe(false);
    document.body.replaceChildren();
    const { el: old } = await mount<VetoableBell>('<vetoable-bell></vetoable-bell>', waiting(2));
    await until(() => text($(old, '[part=count]')) === '2'); // the test server answers /meta with 404
  });
});
