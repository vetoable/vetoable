// The story's ending (Setup), the display helpers, the product drawings, and the host side of Vetoable's windows
// (PersonRoot: tokens per sandbox, the windows' open events) - each in the cases a visitor can meet.
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { MockSandboxApi } from '../src/api/mock';
import { guardWrites } from '../src/api/gesture';
import { formatMoney, formatMoneyShort, formatTime, formatValue, statusLabel } from '../src/lib/format';
import { PersonRoot, clientFor, peopleCell, setPeople, setTransport } from '../src/library/windows';
import { SandboxContext } from '../src/state/context';
import { Setup } from '../src/story/Setup';
import { ProductIcon } from '../src/windows/ProductIcon';

afterEach(() => cleanup());

describe('display helpers', () => {
  it('money, short money, values of a diff and status words', () => {
    expect(formatMoney(49.9)).toBe('$49.90');
    expect(formatMoneyShort(5000)).toBe('$5,000');
    expect(formatMoneyShort(49.9)).toBe('$49.90');
    expect(formatValue(null, 'money')).toBe('—');
    expect(formatValue('x@y', 'masked')).toBe('***');
    expect(formatValue(86.4, 'money')).toBe('$86.40');
    expect(formatValue('86.4', 'money')).toBe('$86.40');
    expect(formatValue(' ', 'money')).toBe(' ');
    expect(formatValue('abc', 'money')).toBe('abc');
    expect(formatValue(7, 'text')).toBe('7');
    expect(statusLabel('taken-back')).toBe('taken back');
    expect(statusLabel('out-of-date')).toBe('out of date');
  });
  it('a time is the visitor’s local time; a broken one shows nothing', () => {
    expect(formatTime('not a date')).toBe('');
    expect(formatTime('2026-12-13T10:00:00Z')).toMatch(/\d/);
  });
});

describe('product drawings', () => {
  it.each([
    ['Ceramic vase, blue', 'vase'],
    ['Wine glasses', 'glass'],
    ['Espresso cups', 'cup'],
    ['Salad bowls', 'bowl'],
    ['Stoneware dinner plates', 'plate'],
    ['Linen napkins', 'napkin'],
  ])('%s is drawn as a %s, decorative only', (product, kind) => {
    const { container } = render(<ProductIcon product={product} />);
    const svg = container.querySelector('svg.product-icon')!;
    expect(svg.getAttribute('data-kind')).toBe(kind);
    expect(svg.getAttribute('aria-hidden')).toBe('true');
  });
});

describe('the ending: what it takes, and one way to ask for access', () => {
  it('shows the registration line, the shop’s real $500 policy and a Request access mail link', async () => {
    const api = new MockSandboxApi({ latency: 0, speed: 0 });
    const data = await api.createSession().then(() => api.getState());
    render(
      <SandboxContext.Provider value={{ api: guardWrites(api), data, reload: async () => undefined }}>
        <Setup />
      </SandboxContext.Provider>,
    );
    expect(screen.getByRole('heading', { name: 'Try this in your .NET app' })).toBeTruthy();
    await waitFor(() => expect(document.body.textContent).toContain('AddVetoable<OpsContext>()'));
    expect(document.body.textContent).toContain('OneApprovalUpTo');
    expect(document.body.textContent).toContain('RefundService.cs');
    const link = screen.getByRole('link', { name: 'Request access' });
    expect(link.getAttribute('href')).toBe('mailto:hello@vetoable.dev?subject=Vetoable%20access');
  });
});

describe('PersonRoot: the windows of one person, in the sandbox the tab is on', () => {
  afterEach(() => setTransport(null));

  it('waits for the sandbox’s tokens, then signs in; a new sandbox gets new clients', () => {
    setTransport(null);
    setPeople('cell-a', { nora: 'token-a' });
    expect(peopleCell()).toBe('cell-a');
    const a = clientFor('nora');
    expect(clientFor('nora')).toBe(a); // one client per person and sandbox
    const { rerender } = render(<PersonRoot person="nora" cellId="cell-b"><p>windows</p></PersonRoot>);
    expect(screen.getByRole('status').textContent).toBe('Opening the new sandbox…'); // never the old sandbox's token
    act(() => setPeople('cell-b', { nora: 'token-b' }));
    rerender(<PersonRoot person="nora" cellId="cell-b"><p>windows</p></PersonRoot>);
    expect(screen.getByText('windows')).toBeTruthy();
    expect(clientFor('nora')).not.toBe(a);
  });

  it('opens a change or a run a window asks for, keeps the lists’ own, and closes', () => {
    setPeople('cell-c', { priya: 'token-c' });
    render(
      <PersonRoot person="priya" cellId="cell-c">
        <span data-testid="badge" />
        <vetoable-changes data-testid="list" />
      </PersonRoot>,
    );
    const fire = (el: Element, name: string, detail: unknown) => {
      const e = new CustomEvent(name, { detail, bubbles: true, composed: true, cancelable: true });
      act(() => void el.dispatchEvent(e));
      return e;
    };
    // a list opens its own changes inline: the host leaves its event alone
    expect(fire(screen.getByTestId('list'), 'vetoable-open', { changeId: 'c1' }).defaultPrevented).toBe(false);
    expect(screen.queryByRole('region', { name: 'Opened change' })).toBeNull();
    // an event without an id opens nothing
    expect(fire(screen.getByTestId('badge'), 'vetoable-open', {}).defaultPrevented).toBe(false);
    // a badge's change opens above the windows, as Vetoable's own card
    expect(fire(screen.getByTestId('badge'), 'vetoable-open', { changeId: 'c1' }).defaultPrevented).toBe(true);
    const change = screen.getByRole('region', { name: 'Opened change' });
    expect(change.querySelector('vetoable-change')?.getAttribute('change-id')).toBe('c1');
    // a run replaces it
    fire(screen.getByTestId('badge'), 'vetoable-open-run', { runId: 'r1' });
    expect(screen.getByRole('region', { name: 'Opened assistant run' }).querySelector('vetoable-agent-run')?.getAttribute('run-id')).toBe('r1');
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(screen.queryByRole('region', { name: /Opened/ })).toBeNull();
  });
});
