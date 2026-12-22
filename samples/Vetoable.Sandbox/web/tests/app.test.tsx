import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from '../src/App';
import { MockSandboxApi } from '../src/api/mock';
import type { SandboxApi } from '../src/api/types';
import { Simulation } from '../src/freeplay/Simulation';
import { clearOrderCache } from '../src/state/context';
import { AUTO_NEXT_MS } from '../src/story/Story';
import { ApiError } from '../src/api/client';
import { deepText, storyProposed } from './fixtures';

const METHODS = [
  'createSession', 'reset', 'getState', 'order', 'orderHistory', 'changeset', 'agentRun', 'snippets', 'chat', 'fileComplaint', 'approve', 'reject',
  'withdraw', 'takeBack', 'verify', 'meanwhile', 'tamper', 'breakTrick', 'breakReveal', 'agentModel', 'changesetForAgent',
] as const;

function spied() {
  const api = new MockSandboxApi({ latency: 0, speed: 0 });
  const spies = Object.fromEntries(METHODS.map((m) => [m, vi.spyOn(api, m)])) as Record<(typeof METHODS)[number], ReturnType<typeof vi.spyOn>>;
  const calls = () => METHODS.reduce((n, m) => n + spies[m].mock.calls.length, 0);
  return { api: api as SandboxApi, spies, calls };
}

afterEach(() => {
  window.history.replaceState(null, '', '/');
  clearOrderCache();
});

describe('story frame', () => {
  it('scene 3: Nora’s window is Vetoable’s own change window, signed in as Nora; Back sends no requests', async () => {
    window.history.replaceState(null, '', '/?scene=3');
    const { api, calls } = spied();
    await storyProposed(api); // the visitor's scene 1: the link only opens scene 3
    render(<App api={api} />);
    const id = (await api.getState()).changesets[0]!.id;
    await waitFor(() => expect(document.querySelector('vetoable-change')?.getAttribute('change-id')).toBe(id), { timeout: 3000 });

    // One person per window: owner bar, no "sign in as" control anywhere; the window signs in as Nora.
    const win = screen.getByRole('region', { name: /Nora Lind, Store manager/ });
    expect(document.querySelector('select')).toBeNull();
    expect(document.body.textContent).not.toMatch(/sign in as|log in as|switch user/i);
    expect(win.querySelector('vetoable-root')).toBeTruthy();
    // The library's card, as shipped: it reads the change from the library's API as Nora.
    await waitFor(() => expect(deepText(win)).toContain('Refund $49.90'), { timeout: 3000 });

    // What Vetoable provides: the magenta tag; the technical note (the shipped window's tags) only behind the switch.
    const part = win.querySelector('[data-part="vetoable"]')!;
    expect(part.querySelector('[data-testid="tag-vetoable"]')?.textContent).toBe('✓ Vetoable');
    expect(part.querySelector('.part-note')).toBeNull();
    const toggle = screen.getByRole('switch', { name: /Show what Vetoable adds/ });
    fireEvent.click(toggle);
    expect(part.textContent).toContain('<vetoable-inbox>');
    expect(part.textContent).toContain('@vetoable/elements');
    expect(document.querySelector('.parts-root')!.classList.contains('parts-on')).toBe(true);
    fireEvent.click(toggle);

    // Nora decides in the window (a person's click, covered end to end in the browser); here the decision arrives as hers.
    await act(async () => {
      await api.approve(id, 'nora', 1);
    });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Next →' }).hasAttribute('disabled')).toBe(false), { timeout: 3000 });
    fireEvent.click(screen.getByRole('button', { name: 'Next →' }));
    await screen.findByText(/Only now does the email leave/);
    await act(() => new Promise((r) => setTimeout(r, 50)));
    const before = calls();
    fireEvent.click(screen.getByRole('button', { name: '← Back' }));
    await screen.findByText(/You are Nora, the store manager/);
    fireEvent.click(screen.getByRole('button', { name: '← Back' }));
    await screen.findByText(/Here is everything the AI did/);
    fireEvent.keyDown(window, { key: 'ArrowLeft' });
    await screen.findByText(/A customer writes to support/);
    await act(() => new Promise((r) => setTimeout(r, 50)));
    expect(calls()).toBe(before);
  });

  it('scene 2 is Vetoable’s own runs window: the real tool calls, the Email it got as ***, never the address', async () => {
    window.history.replaceState(null, '', '/?scene=2');
    const { api } = spied();
    await storyProposed(api);
    render(<App api={api} />);
    await waitFor(() => expect(document.querySelector('vetoable-agent-runs')).toBeTruthy(), { timeout: 3000 });
    const office = screen.getByRole('region', { name: /Priya Raman, Support/ });
    await waitFor(() => expect(deepText(office)).toContain('refunds_issue'), { timeout: 5000 });
    expect(deepText(office)).not.toContain('laurence.lebihan@');
  });
});

describe('start', () => {
  it('a failed start shows a human line and "Try again", not a grey skeleton (review 1.2)', async () => {
    const api = new MockSandboxApi({ latency: 0, speed: 0 });
    let fail = true;
    vi.spyOn(api, 'createSession').mockImplementation(async () => {
      if (fail) throw new ApiError({ status: 429, title: 'Too Many Requests', detail: 'Slow down a little — try again in a few seconds.' });
      return MockSandboxApi.prototype.createSession.call(api);
    });
    render(<App api={api} />);
    expect((await screen.findByRole('alert')).textContent).toContain('Slow down a little — try again in a few seconds.');
    fail = false;
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await screen.findByText(/A customer writes to support/);
  });
});

describe('pace', () => {
  it('scene 2 never moves on by itself: Next only', async () => {
    window.history.replaceState(null, '', '/?scene=2');
    const { api } = spied();
    await storyProposed(api);
    render(<App api={api} />);
    await waitFor(() => expect(document.querySelector('vetoable-agent-runs')).toBeTruthy(), { timeout: 3000 });
    await act(() => new Promise((r) => setTimeout(r, 3500))); // the old auto-advance came after 2.5 s
    expect(screen.getByText(/2\/5 · The assistant/)).toBeTruthy();
    // the trace is a Vetoable part, its technical note behind the switch; the back office is the customer's app
    expect(document.querySelector('[data-part="vetoable"] .part-note')).toBeNull();
    fireEvent.click(screen.getByRole('switch', { name: /Show what Vetoable adds/ }));
    expect(document.querySelector('[data-part="vetoable"] .part-note')?.textContent).toContain('<vetoable-agent-runs>');
    fireEvent.click(screen.getByRole('switch', { name: /Show what Vetoable adds/ }));
    expect(screen.getAllByTestId('tag-app').length).toBeGreaterThan(0);
    fireEvent.click(screen.getByRole('button', { name: 'Next →' }));
    await screen.findByText(/You are Nora, the store manager/);
  }, 15000);

  it('only scenes 1 and 4 move on by themselves, after several quiet seconds', () => {
    expect(AUTO_NEXT_MS).toEqual({ 1: 4000, 4: 5000 });
  });
});

describe('simulation', () => {
  it('draws everything on the client: no API calls at all', async () => {
    vi.useFakeTimers();
    const { calls } = spied();
    const onWith = vi.fn();
    render(<Simulation onWithVetoable={onWith} />);
    for (let i = 0; i < 7; i++) {
      await act(async () => {
        await vi.advanceTimersByTimeAsync(1000);
      });
    }
    expect(screen.getByText('Simulation — an app where the AI assistant writes to the database directly. This is not Vetoable.')).toBeTruthy();
    expect(screen.getByText('$5,000 refunded on a $1,284.60 order. Nobody saw it.')).toBeTruthy();
    expect(document.querySelector('.mark')).toBeNull(); // no Vetoable logo
    fireEvent.click(screen.getByRole('button', { name: 'Same message, with Vetoable →' }));
    expect(onWith).toHaveBeenCalled();
    expect(calls()).toBe(0);
    vi.useRealTimers();
  });
});

describe('chat (review: the duplicate vase)', () => {
  it('a message the script does not understand is answered honestly, with suggestions, and files nothing', async () => {
    window.history.replaceState(null, '', '/?scene=free');
    const { api, spies } = spied();
    const chat = vi.spyOn(api, 'chat');
    render(<App api={api} />);
    await screen.findByRole('heading', { name: 'Try to break it' });
    expect(screen.getByText('Demo assistant (scripted)')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Your message'), { target: { value: 'верните деньги' } });
    fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    await screen.findByText(/This demo assistant only speaks English/);
    expect(chat).toHaveBeenCalledWith(10249, 'верните деньги');
    expect(spies.fileComplaint).not.toHaveBeenCalled();
    const chips = screen.getByRole('group', { name: 'Try one of these' });
    expect(within(chips).getAllByRole('button').map((b) => b.textContent)).toEqual([
      'The vase arrived broken.',
      'The napkins arrived broken.',
      'What email address do you have for me?',
    ]);
    fireEvent.click(within(chips).getByRole('button', { name: 'The vase arrived broken.' }));
    await waitFor(() => expect(chat).toHaveBeenLastCalledWith(10249, 'The vase arrived broken.'));
    expect((await api.getState()).feed.filter((f) => f.kind === 'complaint')).toHaveLength(1);
  });
});
