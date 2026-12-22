// Vetoable.Blazor's JS initializer (src/Vetoable.Blazor/wwwroot/Vetoable.Blazor.lib.module.js): it registers every window
// event the C# side declares (VetoableEvents.cs, read here so the two lists cannot drift), once per Blazor instance, and the
// event args are the event's detail.
import { describe, expect, it, vi } from 'vitest';
// @ts-expect-error: plain JS shipped by the Blazor package
import * as initializer from '../../../../src/Vetoable.Blazor/wwwroot/Vetoable.Blazor.lib.module.js';
import declared from '../../../../src/Vetoable.Blazor/VetoableEvents.cs?raw';

type Registered = { createEventArgs: (e: { detail?: unknown }) => unknown };
const fakeBlazor = () => {
  const calls = new Map<string, Registered>();
  return { calls, registerCustomEventType: vi.fn((name: string, options: Registered) => calls.set(name, options)) };
};

describe('Vetoable.Blazor.lib.module.js', () => {
  it('registers exactly the events VetoableEvents.cs declares', () => {
    const blazor = fakeBlazor();
    (initializer as { afterWebStarted: (b: unknown) => void }).afterWebStarted(blazor);
    const inCSharp = [...(declared as string).matchAll(/\[EventHandler\("on(vetoable-[\w-]+)"/g)].map((m) => m[1]).sort();
    expect(inCSharp.length).toBeGreaterThanOrEqual(6);
    expect([...blazor.calls.keys()].sort()).toEqual(inCSharp);
  });

  it('once per Blazor instance, whichever start hook runs', () => {
    const blazor = fakeBlazor();
    const m = initializer as { afterWebStarted: (b: unknown) => void; afterStarted: (b: unknown) => void };
    m.afterWebStarted(blazor);
    m.afterStarted(blazor);
    m.afterStarted(null);
    expect(blazor.registerCustomEventType).toHaveBeenCalledTimes(blazor.calls.size);
  });

  it("the event args are a copy of the event's detail", () => {
    const blazor = fakeBlazor();
    (initializer as { afterStarted: (b: unknown) => void }).afterStarted(blazor);
    const make = blazor.calls.get('vetoable-decided')!.createEventArgs;
    const detail = { changeId: 'c1', action: 'approve', status: 'approved', version: 2 };
    const args = make({ detail });
    expect(args).toEqual(detail);
    expect(args).not.toBe(detail);
    expect(make({})).toEqual({});
  });
});
