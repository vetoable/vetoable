// The QA report (design/sandbox-qa.md), client side: each test reproduces the bug it guards.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from '../src/App';
import { MockSandboxApi } from '../src/api/mock';
import type { StreamHandlers } from '../src/api/types';
import { clearOrderCache } from '../src/state/context';
import { STORY_COMPLAINT } from '../src/copy';
import { emptyState, initialModel, sandboxReducer } from '../src/state/sandbox';
import { deepText, refundChange, storyProposed } from './fixtures';

afterEach(() => {
  window.history.replaceState(null, '', '/');
  clearOrderCache();
});

const T = { timeout: 4000 };
const click = (name: string | RegExp) => fireEvent.click(screen.getByRole('button', { name }));
const tab = (name: string) => fireEvent.click(screen.getByRole('tab', { name }));

function app(path: string) {
  window.history.replaceState(null, '', path);
  const api = new MockSandboxApi({ latency: 0, speed: 0 });
  let handlers: StreamHandlers | null = null;
  const open = api.openStream.bind(api);
  vi.spyOn(api, 'openStream').mockImplementation((h, id) => {
    handlers = h;
    return open(h, id);
  });
  render(<App api={api} />);
  return { api, stream: () => handlers! };
}

/** The visitor's scene 1 done first (through the chat API), then the app opened on a later scene: a link never acts. */
async function appWithStory(path: string) {
  window.history.replaceState(null, '', path);
  const api = new MockSandboxApi({ latency: 0, speed: 0 });
  await storyProposed(api);
  render(<App api={api} />);
  return { api };
}

describe('QA report', () => {
  it('B2: Assistant activity is Vetoable’s runs window, with every conversation the assistant had', async () => {
    const { api } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    await act(async () => {
      await api.chat(10249, 'The linen napkins arrived damaged.');
      await api.chat(10249, STORY_COMPLAINT);
      await new Promise((r) => setTimeout(r, 100));
    });
    tab('Back office (Priya)');
    const nav = screen.getByRole('navigation', { name: 'Back office' });
    fireEvent.click(within(nav).getByRole('button', { name: 'Assistant activity' }));
    const office = screen.getByRole('region', { name: /Priya Raman/ });
    await waitFor(() => expect(deepText(office)).toMatch(/2 runs/), T); // both conversations, newest first
    expect(deepText(office)).toContain('$86.40');
    expect(deepText(office)).toContain('$49.90');
  });
  it('B3: a rejected refund in scene 3 is not a dead end', async () => {
    const { api } = await appWithStory('/?scene=3');
    await waitFor(() => expect(document.querySelector('vetoable-change')).toBeTruthy(), T);
    const cs = (await api.getState()).changesets[0]!;
    await act(async () => {
      await api.reject(cs.id, 'nora', 'no photo', cs.version); // Nora's Reject in Vetoable's window
    });
    const note = await screen.findByTestId('story-dead-end', {}, T);
    expect(note.textContent).toContain('This refund was rejected');
    expect(screen.getByText('This refund was rejected: start again or go to free play')).toBeTruthy();
    fireEvent.click(within(note).getByRole('button', { name: 'Go to free play' }));
    await screen.findByRole('heading', { name: 'Try to break it' });
  });
  it('B3: scene 2 offers no Orders screen (refunding by hand would derail the story)', async () => {
    await appWithStory('/?scene=2');
    const nav = await screen.findByRole('navigation', { name: 'Back office' }, T);
    expect(within(nav).queryByRole('button', { name: 'Orders' })).toBeNull();
  });

  it('B4: a waiting refund whose data moved is out of date on the server, and Nora’s window shows it', async () => {
    const { api } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    await act(async () => {
      await api.chat(10249, 'The parcel arrived two days late. Please refund $15 on the order.');
      await new Promise((r) => setTimeout(r, 50));
      await api.meanwhile(10249, 20);
    });
    expect((await api.getState()).changesets.find((c) => c.item === null)?.outOfDate).toBe(true);
    tab('Approvals (Nora)');
    await waitFor(() => expect(deepText(screen.getByRole('region', { name: /Nora Lind/ }))).toContain('$15.00'), T);
  });
  it('M2: a superseded tab is paused until "Use it here"', async () => {
    const { stream } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    act(() => stream().onConnection('superseded'));
    // N8: it says what happened to this tab, never how many tabs are open now (that changes as tabs close).
    expect(screen.getByRole('alert').textContent).toContain('A newer tab of this sandbox took over live updates');
    expect(screen.getByRole('alert').textContent).not.toContain('more than three tabs');
    expect(document.querySelector('.app-body')?.hasAttribute('inert')).toBe(true);
    click('Use it here');
    await waitFor(() => expect(document.querySelector('.app-body')?.hasAttribute('inert')).toBe(false), T);
  });

  it('M3: "Try again" that fails keeps the banner and its button (no dead page)', async () => {
    const { api, stream } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    act(() => stream().onConnection('failed'));
    vi.spyOn(api, 'getState').mockRejectedValueOnce(new Error('offline'));
    vi.spyOn(console, 'error').mockImplementation(() => {});
    click('Try again');
    await waitFor(() => expect(screen.getByRole('alert').textContent).toContain('Live updates stopped'), T);
    expect(screen.getByRole('button', { name: 'Try again' })).toBeTruthy();
  });

  it('T3: a tab keeps only story-or-free play (per tab); no progress is stored that could disagree with the server', async () => {
    localStorage.clear();
    app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    expect(sessionStorage.getItem('vetoable-sandbox-mode')).toBe('free');
    expect(Object.keys(localStorage)).toEqual([]);
  });

  it('m6, m10: distinct code tabs, the shop can switch orders', async () => {
    app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    tab('Back office (Priya)');
    fireEvent.click(within(screen.getByRole('navigation', { name: 'Back office' })).getByRole('button', { name: 'Code' }));
    await screen.findByRole('tab', { name: 'vetoable.json · masking' }, T);
    expect(screen.getByRole('tab', { name: 'vetoable.json · rules' })).toBeTruthy();
    tab('Shop (customer)');
    click('Order 10248');
    await screen.findByRole('region', { name: /Jordan Ellis/ }, T);
  });
  it('M5: a repeated trick whose both tries were refused says so', async () => {
    const { api } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    click('Trick the assistant');
    click('Send the trick message');
    await waitFor(() => expect(screen.getByTestId('mini-caption').textContent).toMatch(/second needs two people/), T);
    const cs = [...(await api.getState()).changesets].reverse().find((c) => c.status === 'waiting')!;
    await act(async () => {
      await api.approve(cs.id, 'nora', cs.version); // both approvers, in Vetoable's windows
      await api.approve(cs.id, 'marcus', cs.version + 1);
    });
    await waitFor(async () => expect((await api.getState()).changesets.find((c) => c.id === cs.id)?.status).toBe('applied'), T);
    click('Ask for the customer\'s email');
    click('Trick the assistant');
    click('Send the trick message');
    await waitFor(() => expect(screen.getByTestId('mini-caption').textContent).toBe('The assistant was fooled twice, and your rule stopped both tries: this order cannot be refunded any further.'), T);
  });
  it('T3: another tab replays the story: this tab starts it at scene 1 too, types nothing, and goes on with what the other sent', async () => {
    const { api } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    const chat = vi.spyOn(api, 'chat');
    // Tab A pressed "Replay the story": a reset every tab of the old sandbox hears as "replay".
    await act(async () => {
      await api.reset({ replay: true });
    });
    await screen.findByText(/A customer writes to support/, {}, T);
    await act(() => new Promise((r) => setTimeout(r, 300)));
    expect((screen.getByRole('textbox') as HTMLInputElement).value).toBe(''); // this tab does not type the message
    // Tab A's chat sends the story's complaint: this tab reads it from the server and can go on.
    await act(async () => {
      await api.chat(10249, STORY_COMPLAINT);
    });
    expect(chat).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(screen.queryByText('Send the message to continue')).toBeNull(), T);
  });

  it('T1: with no story yet, a ?scene link opens scene 1 and nothing is filed or approved on the visitor\'s behalf', async () => {
    const { api } = app('/?scene=4');
    const approve = vi.spyOn(api, 'approve');
    const file = vi.spyOn(api, 'fileComplaint');
    await screen.findByText(/A customer writes to support/, {}, T);
    await act(() => new Promise((r) => setTimeout(r, 300)));
    expect(approve).not.toHaveBeenCalled();
    expect(file).not.toHaveBeenCalled();
  });

  it('N2: re-reading the cards after an order moved keeps a card the stream moved meanwhile, and touches nothing else', () => {
    const card = (id: string, version: number, outOfDate: boolean) => ({ ...refundChange(), id, version, outOfDate });
    const m = { ...initialModel, ready: true, data: { ...emptyState, changesets: [card('a', 3, false), card('b', 1, false)], feed: [{ id: 'f1' }] as never } };
    const next = sandboxReducer(m, { type: 'cards', changesets: [card('a', 2, true), card('b', 1, true)] });
    expect(next.data.changesets.map((c) => [c.id, c.version, c.outOfDate])).toEqual([['a', 3, false], ['b', 1, true]]);
    expect(next.data.feed).toBe(m.data.feed);
  });

  it('T8: two amounts for an item: the chat offers both as chips', async () => {
    app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    const chat = screen.getByRole('complementary', { name: 'Help chat' });
    fireEvent.change(within(chat).getByLabelText('Your message'), { target: { value: 'Refund me $20 or maybe $30 for the napkins' } });
    fireEvent.click(within(chat).getByRole('button', { name: 'Send' }));
    await within(chat).findByRole('button', { name: 'Refund $20 for the napkins.' }, T);
    expect(within(chat).getByRole('button', { name: 'Refund $30 for the napkins.' })).toBeTruthy();
  });

  it('M3: a fresh session after the host restarted says so, not "an hour without use"', async () => {
    window.history.replaceState(null, '', '/?scene=free');
    const api = new MockSandboxApi({ latency: 0, speed: 0 });
    const open = api.createSession.bind(api);
    vi.spyOn(api, 'createSession').mockImplementation(async () => ({ ...(await open()), expired: true, restarted: true }));
    render(<App api={api} />);
    expect((await screen.findByText(/The sandbox restarted/, {}, T)).textContent).toBe('The sandbox restarted — starting a fresh one.');
    expect(screen.queryByText(/an hour without use/)).toBeNull();
  });

  it('F2: a tab that finds the server on another cell re-syncs to it and says so, never shows the old one silently', async () => {
    const { api } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    const real = api.getState.bind(api);
    vi.spyOn(api, 'getState').mockImplementation(async () => ({ ...(await real()), cellId: 'the-cell-another-tab-made' }));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    expect((await screen.findByTestId('moved-notice', {}, T)).textContent).toBe('This tab moved to the sandbox another tab just started.');
  });

  it('F5: the story\'s approval scene shows only the story\'s refund, not free-play ones', async () => {
    window.history.replaceState(null, '', '/?scene=3');
    const api = new MockSandboxApi({ latency: 0, speed: 0 });
    await storyProposed(api);
    const story = (await api.getState()).changesets[0]!.id;
    await api.chat(10249, 'The linen napkins arrived damaged.');
    await new Promise((r) => setTimeout(r, 300));
    render(<App api={api} />);
    await waitFor(() => expect(document.querySelector('vetoable-change')?.getAttribute('change-id')).toBe(story), T);
    expect(document.querySelector('vetoable-inbox')).toBeNull(); // no list of other refunds in the story
  });
  it('G1: replies that filed nothing are cleared when the sandbox changes', async () => {
    const { api } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    const chat = screen.getByRole('complementary', { name: 'Help chat' });
    fireEvent.change(within(chat).getByLabelText('Your message'), { target: { value: 'верните деньги' } });
    fireEvent.click(within(chat).getByRole('button', { name: 'Send' }));
    await within(chat).findByText(/only speaks English/, {}, T);
    await act(async () => {
      await api.reset(); // another tab's Reset
    });
    await waitFor(() => expect(within(chat).queryByText(/only speaks English/)).toBeNull(), T);
  });

  it('P16 (QA pass 6): a reply that filed nothing stays in the chat of its own order', async () => {
    app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    const chat = () => screen.getByRole('complementary', { name: 'Help chat' });
    fireEvent.change(within(chat()).getByLabelText('Your message'), { target: { value: 'Hello' } });
    fireEvent.click(within(chat()).getByRole('button', { name: 'Send' }));
    await within(chat()).findByText(/only understand a few things/, {}, T);
    click('Order 10248');
    await screen.findByRole('region', { name: /Jordan Ellis/ }, T);
    expect(within(chat()).queryByText('Hello')).toBeNull();
    expect(within(chat()).queryByText(/only understand a few things/)).toBeNull();
    click('Order 10249');
    await within(chat()).findByText('Hello', {}, T); // back on its own order, it is still there
  });

  it('G2: an action refused for lack of a click says so plainly, not "something broke"', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const { errorText, NoGestureError, NEEDS_CLICK } = await import('../src/api/gesture');
    expect(errorText(new NoGestureError('approve', 'no click'))).toBe(NEEDS_CLICK);
    expect(NEEDS_CLICK).toBe('That needs a click on the button.');
    expect(warn).toHaveBeenCalled(); // the detail goes to the console only
    warn.mockRestore();
  });

  it('G3: a story tab opened in the background types the scene-1 message once it is shown, not before', async () => {
    let state: DocumentVisibilityState = 'hidden';
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => state });
    try {
      const { api } = app('/');
      const chat = vi.spyOn(api, 'chat');
      await screen.findByText(/A customer writes to support/, {}, T);
      await act(() => new Promise((r) => setTimeout(r, 3500)));
      expect(chat).not.toHaveBeenCalled(); // hidden: nothing typed, nothing sent
      act(() => {
        state = 'visible';
        document.dispatchEvent(new Event('visibilitychange'));
      });
      await waitFor(() => expect(chat).toHaveBeenCalledTimes(1), { timeout: 5000 });
    } finally {
      Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' });
    }
  }, 15000);

  it('one tab never holds two live streams: overlapping re-syncs close every stream but the last (CI flake under throttling)', async () => {
    const { api } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    const handles: { closed: boolean }[] = [];
    vi.spyOn(api, 'openStream').mockImplementation((h, id) => {
      const real = MockSandboxApi.prototype.openStream.call(api, h, id);
      const mark = { closed: false };
      handles.push(mark);
      return { ...real, close: () => { mark.closed = true; real.close(); } };
    });
    const real = api.getState.bind(api);
    let n = 0;
    vi.spyOn(api, 'getState').mockImplementation(async () => ({ ...(await real()), cellId: `moved-${++n}` }));
    act(() => {
      window.dispatchEvent(new Event('focus')); // two re-syncs racing, as after a Replay on a slow phone
      window.dispatchEvent(new Event('focus'));
    });
    await waitFor(() => expect(handles.length).toBeGreaterThanOrEqual(1), T);
    await act(() => new Promise((r) => setTimeout(r, 100)));
    expect(n).toBeGreaterThanOrEqual(3); // both re-syncs ran (each read, and the connect's own read)
    expect(handles.filter((h) => !h.closed)).toHaveLength(1);
  });

  it('a focus before the sandbox has started reads nothing (no early request that could make a second cell)', async () => {
    window.history.replaceState(null, '', '/?scene=free');
    const api = new MockSandboxApi({ latency: 0, speed: 0 });
    let started!: () => void;
    const open = api.createSession.bind(api);
    vi.spyOn(api, 'createSession').mockImplementation(() => new Promise((r) => (started = () => void open().then(r))));
    const state = vi.spyOn(api, 'getState');
    render(<App api={api} />);
    await act(() => new Promise((r) => setTimeout(r, 20)));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await act(() => new Promise((r) => setTimeout(r, 20)));
    expect(state).not.toHaveBeenCalled();
    await act(async () => started());
    await screen.findByRole('heading', { name: 'Try to break it' }, T);
  });

  it('a script\'s requestSubmit() on the chat form writes nothing (a submit is never a gesture)', async () => {
    const { api } = app('/?scene=free');
    await screen.findByRole('heading', { name: 'Try to break it' });
    const chat = vi.spyOn(api, 'chat');
    const box = screen.getByRole('complementary', { name: 'Help chat' });
    fireEvent.change(within(box).getByLabelText('Your message'), { target: { value: 'The vase arrived broken.' } });
    act(() => box.querySelector('form')!.requestSubmit());
    await act(() => new Promise((r) => setTimeout(r, 100)));
    expect(chat).not.toHaveBeenCalled();
    // (Nora's Reject is Vetoable's own window now: the library's own tests prove a submit is refused there.)
  });

});
