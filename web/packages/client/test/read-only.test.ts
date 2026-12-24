// A read-only client (the console for auditors, ADR 0016 §20): every change reads as nothing this person may do, and a
// write is refused before it is sent - even on a person's click. A view: the server's rights decide what a person may do.
import { afterEach, describe, expect, it } from 'vitest';
import { page, userEvent } from 'vitest/browser';
import { VetoableClient } from '../src/client.js';
import { NoGestureError, guardWrites, withGesture } from '../src/gesture.js';
import { ID, fakeServer, wireChange } from './fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

describe('a read-only client', () => {
  it('shows no rights and refuses writes before sending them', async () => {
    const server = fakeServer([wireChange({ canApprove: true, canWithdraw: true })]);
    const raw = new VetoableClient({ fetch: server.fetch, pollMs: 3_600_000, readOnly: true });
    const api = guardWrites(raw);
    expect(api.readOnly).toBe(true);
    const c = await api.getChangeSet(ID);
    expect(c.can).toEqual({ approve: false, withdraw: false, apply: false, revert: false });
    expect(c.canTakeBack).toBe(false);

    const b = document.createElement('button');
    b.dataset.action = 'approve';
    b.textContent = 'Approve';
    document.body.append(b);
    let said: unknown = null;
    b.addEventListener('click', (e) => void withGesture(e, () => api.approve(ID, 1)).catch((x: unknown) => (said = x)));
    // The click waits for the button a person would see (laid out, with its text), and the refusal for the handler's
    // own answer: neither for a fixed time (the default second is not enough on a loaded machine).
    const button = page.getByRole('button', { name: 'Approve' });
    await expect.element(button, { timeout: 15_000 }).toBeVisible();
    await userEvent.click(button);
    await expect.poll(() => said, { timeout: 15_000 }).toBeInstanceOf(NoGestureError);
    expect((said as NoGestureError).why).toBe('this is a read-only view');
    expect(server.fetch.calls.some((r) => r.method === 'POST')).toBe(false);
    raw.close();
  });

  it('an ordinary client keeps the rights', async () => {
    const server = fakeServer([wireChange({ canApprove: true })]);
    const raw = new VetoableClient({ fetch: server.fetch, pollMs: 3_600_000 });
    expect((await raw.getChangeSet(ID)).can.approve).toBe(true);
    raw.close();
  });
});
