// Keyboard shortcuts through the gesture guard (the windows' visual spec, check 6): each rule has a test here, and a
// mutant of each rule fails one. A shortcut writes only on a trusted keydown of the button's own data-key, not repeated,
// without Ctrl/Alt/Meta, not typed into a field, with the button inside the window or card that caught the key.
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import { VetoableClient } from '../src/client.js';
import { NoGestureError, guardWrites, withGesture, withShortcut } from '../src/gesture.js';
import { ID, fakeServer, wireChange } from './fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

/** A card that has the focus, an Approve button with data-key="a", and a key handler that presses `target()` on any key. */
function setup(opts: { target?: (card: HTMLElement, button: HTMLButtonElement) => Element; field?: boolean } = {}) {
  const server = fakeServer([wireChange({ version: 1 })]);
  const api = guardWrites(new VetoableClient({ fetch: server.fetch, pollMs: 3_600_000 }));
  const card = document.createElement('div');
  card.tabIndex = 0;
  const button = document.createElement('button');
  button.textContent = 'Approve';
  button.dataset.action = 'approve';
  button.dataset.key = 'a';
  card.append(button);
  if (opts.field) card.append(Object.assign(document.createElement('input'), { name: 'reason' }));
  document.body.append(card);
  const outcomes: unknown[] = [];
  card.addEventListener('keydown', (e) => {
    if (e.key === 'Shift' || e.key === 'Control') return;
    const target = opts.target ? opts.target(card, button) : button;
    outcomes.push(
      withShortcut(e, target, () => api.approve(ID, 1)).then(
        () => 'approved',
        (x: unknown) => (x instanceof NoGestureError ? x.why : x),
      ),
    );
  });
  const posts = () => server.fetch.calls.filter((c) => c.method === 'POST').length;
  const settled = async () => Promise.all(outcomes);
  return { card, button, outcomes, posts, settled };
}

describe('a keyboard shortcut through the gesture guard', () => {
  it("writes on a trusted keydown of the button's own key, once", async () => {
    const { card, posts, settled } = setup();
    card.focus();
    await userEvent.keyboard('a');
    expect(await settled()).toEqual(['approved']);
    expect(posts()).toBe(1);
  });

  it('refuses another key', async () => {
    const { card, posts, settled } = setup();
    card.focus();
    await userEvent.keyboard('x');
    expect(await settled()).toEqual(["that key is not this button's"]);
    expect(posts()).toBe(0);
  });

  it('refuses an event a script made', async () => {
    const { card, posts, settled } = setup();
    card.focus();
    card.dispatchEvent(new KeyboardEvent('keydown', { key: 'a', bubbles: true }));
    expect(await settled()).toEqual(['the event did not come from a person']);
    expect(posts()).toBe(0);
  });

  it('refuses a key held down (repeat)', async () => {
    const { card, posts, settled } = setup();
    card.focus();
    await userEvent.keyboard('{a>3/}');
    const said = await settled();
    expect(said[0]).toBe('approved');
    expect(said.slice(1)).toEqual(['a key held down repeats', 'a key held down repeats']);
    expect(posts()).toBe(1);
  });

  it('refuses Ctrl/Alt/Cmd with the key', async () => {
    const { card, posts, settled } = setup();
    card.focus();
    await userEvent.keyboard('{Control>}a{/Control}');
    expect(await settled()).toEqual(['a shortcut has no Ctrl, Alt or Cmd']);
    expect(posts()).toBe(0);
  });

  it('refuses a key typed into a field', async () => {
    const { card, posts, settled } = setup({ field: true });
    card.querySelector('input')!.focus();
    await userEvent.keyboard('a');
    expect(await settled()).toEqual(['a key typed into a field is text']);
    expect(posts()).toBe(0);
  });

  it('refuses a button outside the window that caught the key', async () => {
    const other = () => {
      const b = document.createElement('button');
      b.dataset.action = 'approve';
      b.dataset.key = 'a';
      document.body.append(b);
      return b;
    };
    const { card, posts, settled } = setup({ target: () => other() });
    card.focus();
    await userEvent.keyboard('a');
    expect(await settled()).toEqual(['the button is not in the window that has the focus']);
    expect(posts()).toBe(0);
  });

  it('refuses a disabled button', async () => {
    const { card, button, posts, settled } = setup();
    button.disabled = true;
    card.focus();
    await userEvent.keyboard('a');
    expect(await settled()).toEqual(['the button is disabled']);
    expect(posts()).toBe(0);
  });

  it("refuses a button of another action, even with the right key", async () => {
    const { card, button, posts, settled } = setup();
    button.dataset.action = 'reject';
    card.focus();
    await userEvent.keyboard('a');
    expect(await settled()).toEqual(["the element clicked is not this action's"]);
    expect(posts()).toBe(0);
  });

  it('refuses anything but a key press handed to withShortcut (a click is a click)', async () => {
    const server = fakeServer([wireChange({ version: 1 })]);
    const api = guardWrites(new VetoableClient({ fetch: server.fetch, pollMs: 3_600_000 }));
    const card = document.createElement('div');
    const button = document.createElement('button');
    button.dataset.action = 'approve';
    button.dataset.key = 'a';
    card.append(button);
    document.body.append(card);
    let said: unknown = null;
    card.addEventListener('click', (e) => void withShortcut(e as unknown as KeyboardEvent, button, () => api.approve(ID, 1)).catch((x: NoGestureError) => (said = x.why)));
    await userEvent.click(button);
    await expect.poll(() => said).toBe('a shortcut is a key press');
    expect(server.fetch.calls.filter((c) => c.method === 'POST')).toHaveLength(0);
  });

  it('a letter key is still no gesture without withShortcut', async () => {
    const server = fakeServer([wireChange({ version: 1 })]);
    const api = guardWrites(new VetoableClient({ fetch: server.fetch, pollMs: 3_600_000 }));
    const b = document.createElement('div');
    b.tabIndex = 0;
    b.dataset.action = 'approve';
    b.dataset.key = 'a';
    document.body.append(b);
    let said: unknown = null;
    b.addEventListener('keydown', (e) => void withGesture(e, () => api.approve(ID, 1)).catch((x: NoGestureError) => (said = x.why)));
    b.focus();
    await userEvent.keyboard('a');
    await expect.poll(() => said).toBe('a keydown is not a click');
  });
});
