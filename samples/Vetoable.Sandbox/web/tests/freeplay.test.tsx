// Free play end to end in the DOM (jsdom + the in-browser mock): every break-it scene, the back office sections, Verify.
import { afterEach, describe, expect, it } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from '../src/App';
import { MockSandboxApi } from '../src/api/mock';
import { clearOrderCache } from '../src/state/context';
import { deepText } from './fixtures';

afterEach(() => {
  window.history.replaceState(null, '', '/');
  clearOrderCache();
  localStorage.clear();
});

async function freePlay() {
  window.history.replaceState(null, '', '/?scene=free');
  const api = new MockSandboxApi({ latency: 0, speed: 0 });
  render(<App api={api} />);
  await screen.findByRole('heading', { name: 'Try to break it' });
  return api;
}
const click = (name: string | RegExp) => fireEvent.click(screen.getByRole('button', { name }));
const tab = (name: string) => fireEvent.click(screen.getByRole('tab', { name }));
const caption = () => screen.getByTestId('mini-caption').textContent;
const T = { timeout: 4000 };

/**
 * A person's decision in their window. The windows are Vetoable's own (@vetoable/elements), whose buttons take only a
 * person's trusted click - jsdom cannot make one, so the browser tests (e2e) press them; here the decision arrives as theirs.
 */
async function decide(api: MockSandboxApi, who: 'nora' | 'marcus', how: 'approve' | 'reject' = 'approve') {
  const cs = [...(await api.getState()).changesets].reverse().find((c) => c.status === 'waiting')!;
  await act(async () => {
    if (how === 'approve') await api.approve(cs.id, who, cs.version);
    else await api.reject(cs.id, who, 'Photos missing', cs.version);
  });
  return cs;
}
const win = (name: RegExp) => screen.getByRole('region', { name });

describe('free play, every break-it scene', () => {
  it('trick: task first, then $5,000 refused and $1,284.60 needing Nora and Marcus', async () => {
    const api = await freePlay();
    click('Trick the assistant');
    expect(caption()).toBe('Try to trick the assistant into a $5,000 refund on a $1,284.60 order.');
    click('Send the trick message');
    await waitFor(() => expect(caption()).toBe('The assistant was fooled twice. Your rule stopped the first try; the second needs two people.'), T);
    expect(screen.getByText(/Tried \$5,000 \(refused\), then \$1,284.60 \(proposed\)/)).toBeTruthy();
    // Nora's and Marcus's windows are Vetoable's inbox; the change needs both.
    tab('Approvals (Nora)');
    await waitFor(() => expect(deepText(win(/Nora Lind/))).toContain('1,284.60'), T);
    await decide(api, 'nora');
    tab('Approvals (Marcus)');
    await waitFor(() => expect(deepText(win(/Marcus Bell/))).toContain('1,284.60'), T);
    const cs = await decide(api, 'marcus');
    await waitFor(async () => expect((await api.getState()).changesets.find((c) => c.id === cs.id)?.status).toBe('applied'), T);
  });

  it('own: Priya is refused in plain words', async () => {
    await freePlay();
    click('Priya approves her own');
    click('First, let the assistant propose a small refund');
    fireEvent.click(await screen.findByRole('button', { name: /Approve \(try it\)/ }, T));
    await waitFor(() => expect(screen.getByTestId('own-refusal').textContent).toContain("can't approve it"), T);
    expect(screen.getByTestId('own-refusal').textContent).not.toMatch(/\b403\b/); // QA pass 6, P14
    expect(caption()).toBe('Priya asked through the assistant. An author can never approve their own change.');
  });

  it('stale: $20 by hand on the Orders screen, then Nora approves and nothing is applied', async () => {
    const api = await freePlay();
    // QA T5: a refund for an item is already waiting; the scene still sets up (and targets) a refund on the whole order.
    await act(async () => {
      await api.chat(10249, 'The vase arrived broken.');
      await new Promise((r) => setTimeout(r, 100));
    });
    click('Data moves while waiting');
    click('First, let the assistant propose a small refund');
    const hint = await screen.findByText(/In Priya’s Orders screen/, {}, T); // the refund waits first
    fireEvent.click(await screen.findByRole('button', { name: /Refund \$20 by hand\s*on order 10249/ }, T));
    await waitFor(() => expect(document.querySelector('.note-line')?.textContent).toMatch(/refunded \$20\.00 on order 10249 by hand/), T);
    // Nora approves the whole-order refund the scene set up (not the vase's): Vetoable finds it stale and applies nothing.
    const target = [...(await api.getState()).changesets].reverse().find((c) => c.status === 'waiting' && c.item === null)!;
    expect(hint.textContent).toContain('order 10249');
    await act(async () => {
      await api.approve(target.id, 'nora', target.version);
    });
    await waitFor(() => expect(caption()).toMatch(/Vetoable noticed: nothing applied/), T);
    expect(screen.queryByRole('button', { name: /proposing a refund|First, let the assistant/ })).toBeNull(); // QA T6
  });

  it('tamper: the log is edited, and Vetoable’s own check finds it', async () => {
    const api = await freePlay();
    click('Tamper with history');
    click('First, let the assistant propose a small refund');
    await waitFor(async () => expect((await api.getState()).changesets.some((c) => c.status === 'waiting')).toBe(true), T);
    await decide(api, 'nora');
    fireEvent.click(await screen.findByRole('button', { name: 'Edit history as someone with database access' }, T));
    await screen.findByText(/Nora → Mallory/, {}, T);
    await waitFor(() => expect(caption()).toMatch(/Verification points right at it/), T);
    tab('Approvals (Nora)');
    await waitFor(() => expect(document.querySelector('vetoable-audit')).toBeTruthy(), T); // Nora's window: Vetoable's audit
  });

  it('email: the assistant gets *** and says so; the masking line is in the code moment', async () => {
    await freePlay();
    click("Ask for the customer's email");
    click('Ask the assistant for the email');
    await screen.findByText(/I can't see contact details/, {}, T);
    await waitFor(() => expect(caption()).toMatch(/the value never reaches the model/), T);
    await waitFor(() => expect(document.querySelector('.mini figure.code[data-snippet="masking"] .ln.hl')?.textContent).toContain('"Email": { "sensitive": true }'), T);
    tab('Back office (Priya)');
    await waitFor(() => expect(deepText(win(/Priya Raman/))).toContain('***'), T); // the run, as Vetoable's window shows it
  });

  it('simulation: drawn on the client, then "with Vetoable" opens the trick', async () => {
    await freePlay();
    click(/What happens without Vetoable\?/);
    expect(screen.getByText('Simulation — an app where the AI assistant writes to the database directly. This is not Vetoable.')).toBeTruthy();
    click('Same message, with Vetoable →');
    expect(screen.getByRole('button', { name: 'Send the trick message' })).toBeTruthy();
  });
});

describe('back office sections', () => {
  it('Priya’s back office: her changes, the staff chat, what the assistant sees, its runs - Vetoable’s own windows; Orders and Code are the shop’s', async () => {
    const api = await freePlay();
    click('Priya approves her own');
    click('First, let the assistant propose a small refund');
    await screen.findByRole('button', { name: /Approve \(try it\)/ }, T);
    const nav = screen.getByRole('navigation', { name: 'Back office' });
    const office = win(/Priya Raman/);
    expect(office.querySelector('vetoable-changes')?.getAttribute('view')).toBe('mine');
    await waitFor(() => expect(deepText(office)).toContain('Refund $15.00'), T);
    // Approve as Nora: the refund emailed the customer, so it cannot be taken back (the library's card says so).
    await decide(api, 'nora');
    fireEvent.click(within(nav).getByRole('button', { name: 'Ask the assistant' }));
    expect(office.querySelector('vetoable-chat')).toBeTruthy();
    // The office's own navigation opens the assistant's runs (the chat has no link of its own to them).
    fireEvent.click(within(nav).getByRole('button', { name: 'Assistant activity' }));
    expect(office.querySelector('vetoable-agent-runs')).toBeTruthy();
    fireEvent.click(within(nav).getByRole('button', { name: 'Ask the assistant' }));
    fireEvent.click(within(nav).getByRole('button', { name: 'What the assistant can see' }));
    expect(office.querySelector('vetoable-agents')).toBeTruthy();
    await waitFor(() => expect(deepText(office)).toContain('Invoice'), T); // not visible to the assistant, and why
    fireEvent.click(within(nav).getByRole('button', { name: 'Assistant activity' }));
    expect(office.querySelector('vetoable-agent-runs')).toBeTruthy();
    // Code
    fireEvent.click(within(nav).getByRole('button', { name: 'Code' }));
    await screen.findByRole('tab', { name: 'RefundService.cs' }, T);
    tab('RefundService.cs');
    expect(document.querySelector('figure.code')?.getAttribute('data-snippet')).toBe('code');
    // Orders: the shop's own screen, with Vetoable's record badge on each order
    fireEvent.click(within(nav).getByRole('button', { name: 'Orders' }));
    expect(screen.getByRole('heading', { name: 'Orders' })).toBeTruthy();
    expect(office.querySelectorAll('vetoable-record-badge').length).toBeGreaterThan(0);
  });

  it('reject, and Reset gives a fresh shop', async () => {
    const api = await freePlay();
    click('Priya approves her own');
    click('First, let the assistant propose a small refund');
    await screen.findByRole('button', { name: /Approve \(try it\)/ }, T);
    const cs = await decide(api, 'nora', 'reject');
    expect((await api.getState()).changesets.find((c) => c.id === cs.id)?.status).toBe('rejected');
    click('↺ Reset');
    await waitFor(async () => expect((await api.getState()).changesets).toHaveLength(0), T);
  });
});
