// U10 in a real browser: a person's click is trusted; dispatchEvent and element.click() are not. No test switch exists.
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import { VetoableClient } from '../src/client.js';
import { NoGestureError, READS, guardWrites, withGesture } from '../src/gesture.js';
import { ID, fakeServer, wireChange } from './fixtures.js';

function setup() {
  const server = fakeServer([wireChange({ version: 1 }), wireChange({ id: 'b', version: 1 })]);
  const client = new VetoableClient({ fetch: server.fetch });
  const api = guardWrites(client);
  const results: Array<Promise<unknown>> = [];
  const button = (action: string, body: (e: Event) => Promise<unknown>, type = 'click') => {
    const b = document.createElement('button');
    b.textContent = action;
    b.setAttribute('data-action', action);
    b.addEventListener(type, (e) => results.push(withGesture(e, () => body(e)).catch((x: unknown) => x)));
    document.body.append(b);
    return b;
  };
  return { server, client, api, results, button };
}

afterEach(() => {
  document.body.replaceChildren();
});

describe('the gesture guard', () => {
  it('reads are free; every other member needs a gesture (deny by default)', async () => {
    const { api } = setup();
    await expect(api.getChangeSet(ID)).resolves.toMatchObject({ id: ID });
    await expect(api.listChangeSets()).resolves.toBeDefined();
    expect(READS).not.toContain('approve');
    const err = await api.approve(ID, 1).catch((e: unknown) => e);
    expect(err).toBeInstanceOf(NoGestureError);
    expect((err as NoGestureError).why).toMatch(/no click/);
    // A write no one listed is protected too.
    await expect(api.propose('refunds.issue', {})).rejects.toBeInstanceOf(NoGestureError);
    // The guard cannot be changed or bypassed through state.
    expect(Reflect.set(api, 'approve', () => 1)).toBe(false);
    expect((api as unknown as Record<string, unknown>).opts).toBeUndefined();
    expect((api as unknown as Record<symbol, unknown>)[Symbol.iterator]).toBeUndefined();
  });

  it('no free member reaches the transport or writes the cache (review E4-1)', async () => {
    const { api, client } = setup();
    // Everything reachable from the free members, a few levels deep: no request sender, no cache writer.
    const seen = new Set<unknown>();
    const bad: string[] = [];
    const walk = (v: unknown, path: string, depth: number) => {
      if (v === null || (typeof v !== 'object' && typeof v !== 'function') || seen.has(v) || depth > 4) return;
      seen.add(v);
      for (const k of ['send', 'put', 'forget', 'subscribe', 'transport', 'doFetch']) {
        if (typeof (v as Record<string, unknown>)[k] === 'function' || (k === 'transport' && (v as Record<string, unknown>)[k] !== undefined))
          bad.push(`${path}.${k}`);
      }
      if (typeof v === 'object') for (const [k, x] of Object.entries(v as object)) walk(x, `${path}.${k}`, depth + 1);
    };
    for (const name of READS) {
      const value = (api as unknown as Record<string, unknown>)[name];
      if (typeof value !== 'function') walk(value, name, 0);
    }
    expect(bad).toEqual([]);
    expect((api as unknown as Record<string, unknown>).transport).toBeUndefined();
    // The raw client does not hand out its transport or its cache's writers either.
    expect((client as unknown as Record<string, unknown>).transport).toBeUndefined();
    expect((client.changes as unknown as Record<string, unknown>).put).toBeUndefined();
    expect(Object.isFrozen(client.changes)).toBe(true);
    await api.getChangeSet(ID);
    expect(api.changes.get(ID)?.id).toBe(ID); // reading still works
  });

  it('every member of the client is a listed read or refused without a gesture', async () => {
    const { api, client } = setup();
    const names = new Set<string>();
    for (let p = Object.getPrototypeOf(client); p && p !== Object.prototype; p = Object.getPrototypeOf(p))
      for (const n of Object.getOwnPropertyNames(p)) if (n !== 'constructor') names.add(n);
    for (const n of Object.keys(client)) names.add(n);
    const reads = new Set<string>(READS);
    const writes = [...names].filter((n) => !reads.has(n));
    expect(writes).toEqual(expect.arrayContaining(['approve', 'reject', 'withdraw', 'apply', 'revert', 'propose']));
    for (const m of writes) {
      const v = (api as unknown as Record<string, unknown>)[m];
      if (typeof v !== 'function') {
        expect(v, m).toBeUndefined();
        continue;
      }
      await expect((v as () => Promise<unknown>)(), m).rejects.toBeInstanceOf(NoGestureError);
    }
  });

  it('an effect cannot approve through the transport, the prototype or the cache', async () => {
    const { api, server } = setup();
    await api.getChangeSet(ID);
    const attempts = await new Promise<unknown[]>((resolve) =>
      setTimeout(async () => {
        const out: unknown[] = [];
        const anyApi = api as unknown as Record<string, any>;
        try {
          await anyApi.transport.send({ method: 'POST', path: '/changesets/{id}/approve', csrf: true, ifMatch: true }, { params: { id: ID }, version: 1 });
        } catch (e) {
          out.push(e);
        }
        try {
          await Object.getPrototypeOf(api).approve.call(api, ID, 1);
        } catch (e) {
          out.push(e);
        }
        try {
          anyApi.changes.put({ id: ID, version: 99 });
        } catch (e) {
          out.push(e);
        }
        resolve(out);
      }, 0),
    );
    expect(attempts).toHaveLength(3);
    expect(server.fetch.calls.filter((c) => c.method === 'POST')).toHaveLength(0);
    expect(api.changes.get(ID)!.version).toBe(1);
  });

  it("a person's click on the action's own button does it, once", async () => {
    const { api, server, results, button } = setup();
    const b = button('approve', () => api.approve(ID, 1));
    await userEvent.click(b);
    await expect(results[0]).resolves.toMatchObject({ status: 'approved' });
    expect(server.fetch.calls.filter((c) => c.method === 'POST')).toHaveLength(1);
  });

  it('element.click() and dispatchEvent are not a person', async () => {
    const { api, results, button } = setup();
    const b = button('approve', () => api.approve(ID, 1));
    b.click();
    b.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    const errs = (await Promise.all(results)) as NoGestureError[];
    expect(errs.map((e) => e.why)).toEqual(['the event did not come from a person', 'the event did not come from a person']);
  });

  it("a click on another action's button cannot authorize this one", async () => {
    const { api, results, button } = setup();
    const b = button('reject', () => api.approve(ID, 1));
    await userEvent.click(b);
    expect(((await results[0]) as NoGestureError).why).toMatch(/not this action's/);
  });

  it('one click is one write: a second write in the same handler is refused', async () => {
    const { api, results, button } = setup();
    const b = button('approve', () => Promise.all([api.approve(ID, 1), api.approve('b', 1)]));
    await userEvent.click(b);
    expect(await results[0]).toBeInstanceOf(NoGestureError);
  });

  it('a write after an await, or from a timer, is refused', async () => {
    const { api, results, button } = setup();
    const b1 = button('approve', async () => {
      await Promise.resolve();
      return api.approve(ID, 1);
    });
    await userEvent.click(b1);
    expect(await results[0]).toBeInstanceOf(NoGestureError);
    const late = new Promise((r) => setTimeout(() => r(api.withdraw(ID, 1).catch((e: unknown) => e)), 0));
    expect(await late).toBeInstanceOf(NoGestureError);
  });

  it('Enter or Space on a focused button arrive as its click, once; a key handler on a button is refused', async () => {
    const { api, results, button, server } = setup();
    const b = button('approve', () => api.approve(ID, 1));
    b.focus();
    await userEvent.keyboard(' ');
    await expect(results[0]).resolves.toMatchObject({ status: 'approved' });
    // A key handler on a button would be a second write for the same press (keydown, then the click): refused.
    const keyed = button('withdraw', () => api.withdraw('b', 1), 'keydown');
    keyed.focus();
    await userEvent.keyboard('{Enter}');
    expect(((await results[1]) as NoGestureError).why).toMatch(/a key on a button arrives as its click/);
    expect(server.fetch.calls.filter((c) => c.method === 'POST')).toHaveLength(1);
  });

  it('Enter in a field that names the action counts; a focus or a mouse-over does not', async () => {
    const { api, results } = setup();
    const input = document.createElement('input');
    input.setAttribute('data-action', 'reject');
    input.addEventListener('keydown', (e) => results.push(withGesture(e, () => api.reject(ID, 1, 'no')).catch((x: unknown) => x)));
    document.body.append(input);
    input.focus();
    await userEvent.keyboard('{Enter}');
    await expect(results[0]).resolves.toMatchObject({ status: 'rejected' });
    const hover = document.createElement('button');
    hover.setAttribute('data-action', 'withdraw');
    hover.addEventListener('pointerover', (e) => results.push(withGesture(e, () => api.withdraw('b', 1)).catch((x: unknown) => x)));
    document.body.append(hover);
    await userEvent.hover(hover);
    expect(((await results[1]) as NoGestureError).why).toMatch(/is not a click/);
  });

  it('a submit is never a gesture: the browser marks a script\'s requestSubmit() trusted', async () => {
    // form.requestSubmit() and a script's click on a submit button make the browser fire a submit event with
    // isTrusted true: a submit cannot tell a person from a script, so the guard does not take submits at all.
    const { api, results } = setup();
    const form = document.createElement('form');
    form.setAttribute('data-action', 'reject');
    form.innerHTML = '<input name="r" value="no"><button type="submit">Reject</button>';
    const trusted: boolean[] = [];
    form.addEventListener('submit', (e) => {
      e.preventDefault();
      trusted.push(e.isTrusted);
      results.push(withGesture(e, () => api.reject(ID, 1, 'no')).catch((x: unknown) => x));
    });
    document.body.append(form);
    form.requestSubmit();
    form.querySelector('button')!.click();
    await userEvent.click(form.querySelector('button')!); // even a person's click arrives here as a submit
    expect(trusted).toEqual([true, true, true]); // the browser's own words: all three look trusted
    const errs = (await Promise.all(results)) as NoGestureError[];
    expect(errs.every((e) => e instanceof NoGestureError && /a submit is not a click/.test(e.why))).toBe(true);
  });
});
