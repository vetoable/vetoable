// Retro §9: the demo never acts without a person. Runtime guard + a scan of where the writes are called from.
import { describe, expect, it, vi } from 'vitest';
import { fireEvent } from '@testing-library/react';
import { NoGestureError, READS, guardWrites, withGesture } from '../src/api/gesture';
import { HttpSandboxApi } from '../src/api/client';
import { MockSandboxApi } from '../src/api/mock';
import { STORY_COMPLAINT, STORY_ORDER } from '../src/copy';
import type { SandboxApi } from '../src/api/types';

/** Every method an implementation has (prototype chain), minus the constructor. */
const methods = (o: object) => {
  const names = new Set<string>();
  for (let p = Object.getPrototypeOf(o); p && p !== Object.prototype; p = Object.getPrototypeOf(p))
    for (const n of Object.getOwnPropertyNames(p)) if (n !== 'constructor' && typeof Object.getOwnPropertyDescriptor(p, n)?.value === 'function') names.add(n);
  return [...names];
};
const call = (api: unknown, m: string, ...args: unknown[]) => (api as Record<string, (...a: unknown[]) => Promise<unknown>>)[m]!(...args);

/** A button for this action, clicked by a person; the handler runs body inside withGesture, as the app's handlers do. */
function click(action: string, body: () => unknown): unknown {
  const b = document.createElement('button');
  b.setAttribute('data-action', action);
  document.body.append(b);
  let result: unknown;
  b.addEventListener('click', (e) => (result = withGesture(e, body)));
  fireEvent.click(b);
  b.remove();
  return result;
}

describe('gesture guard: everything but the listed reads needs a bound gesture', () => {
  it.each([['mock', () => new MockSandboxApi({ latency: 0, speed: 0 })], ['http', () => new HttpSandboxApi({ fetch: (() => Promise.reject(new Error('no network'))) as unknown as typeof fetch })]] as const)(
    '%s: every method is a listed read or refused without a gesture (a new write is protected by default)',
    async (_, make) => {
      const raw = make() as unknown as SandboxApi;
      const api = guardWrites(raw);
      const reads = new Set<string>(READS);
      const writes = methods(raw).filter((m) => !reads.has(m) && m !== 'request');
      expect(writes.length).toBeGreaterThanOrEqual(11);
      for (const m of writes) await expect(call(api, m), m).rejects.toBeInstanceOf(NoGestureError);
    },
  );

  it('the raw request() is not reachable through the app\'s API', () => {
    const api = guardWrites(new HttpSandboxApi());
    expect((api as unknown as Record<string, unknown>).request).toBeUndefined();
    expect('request' in api).toBe(false);
  });

  it('a click on the action\'s own button authorizes that one write, once', async () => {
    const raw = new MockSandboxApi({ latency: 0, speed: 0 });
    const api = guardWrites(raw);
    await expect(click('chat', () => api.chat(10249, 'The vase arrived broken.'))).resolves.toMatchObject({ understood: true });
    // The same event twice: the second write is refused.
    await expect(click('chat', () => [api.chat(10249, 'hello'), api.chat(10249, 'hello')][1])).rejects.toBeInstanceOf(NoGestureError);
    // Another action's button: refused (a click on Next or Replay does not approve).
    await expect(click('next', () => api.approve('x', 'nora', null))).rejects.toThrow(/not this action's/);
  });

  it('an effect right after a click (Next) gets nothing: the gesture ended with the handler', async () => {
    const api = guardWrites(new MockSandboxApi({ latency: 0, speed: 0 }));
    let later: Promise<unknown> | null = null;
    click('next', () => {
      setTimeout(() => {
        later = api.approve('x', 'nora', null); // what an effect after navigation would do
        later.catch(() => undefined);
      }, 0);
    });
    await new Promise((r) => setTimeout(r, 10));
    await expect(later).rejects.toBeInstanceOf(NoGestureError);
    await expect(api.reset()).rejects.toBeInstanceOf(NoGestureError);
  });

  it('a submit is never a gesture: a script\'s requestSubmit() fires a trusted submit, so submits are not taken at all', async () => {
    const api = guardWrites(new MockSandboxApi({ latency: 0, speed: 0 }));
    const form = document.createElement('form');
    form.setAttribute('data-action', 'chat reject approve');
    let result: Promise<unknown> | null = null;
    form.addEventListener('submit', (e) => {
      e.preventDefault();
      result = withGesture(e, () => api.chat(10249, 'The vase arrived broken.'));
    });
    document.body.append(form);
    form.requestSubmit(); // a script; the browser marks this submit trusted (test setup does the same)
    form.remove();
    await expect(result).rejects.toThrow(/a submit is not a click/);
  });

  it('a key press on a button is not a gesture (its trusted click is); Enter on a field is', async () => {
    const api = guardWrites(new MockSandboxApi({ latency: 0, speed: 0 }));
    const keyOn = (el: HTMLElement, key: string) => {
      el.setAttribute('data-action', 'chat');
      document.body.append(el);
      let result: unknown;
      el.addEventListener('keydown', (e) => (result = withGesture(e, () => api.chat(10249, 'The vase arrived broken.'))));
      fireEvent.keyDown(el, { key });
      el.remove();
      return result as Promise<unknown>;
    };
    await expect(keyOn(document.createElement('button'), ' ')).rejects.toBeInstanceOf(NoGestureError);
    await expect(keyOn(document.createElement('button'), 'Enter')).rejects.toBeInstanceOf(NoGestureError);
    await expect(keyOn(document.createElement('textarea'), ' ')).rejects.toBeInstanceOf(NoGestureError);
    await expect(keyOn(document.createElement('textarea'), 'Enter')).resolves.toMatchObject({ understood: true });
  });

  it('an untrusted event (made by code) authorizes nothing', async () => {
    const api = guardWrites(new MockSandboxApi({ latency: 0, speed: 0 }));
    const b = document.createElement('button');
    b.setAttribute('data-action', 'approve');
    const forged = new MouseEvent('click');
    Object.defineProperty(forged, 'currentTarget', { value: b });
    await expect(withGesture(forged, () => api.approve('x', 'nora', null))).rejects.toThrow(/did not come from a person/);
  });

  it('the one named exception sends exactly the scene-1 customer message, nothing else, without a gesture', async () => {
    const raw = new MockSandboxApi({ latency: 0, speed: 0 });
    const chat = vi.spyOn(raw, 'chat');
    await guardWrites(raw).sendSceneOneMessage();
    expect(chat).toHaveBeenCalledWith(STORY_ORDER, STORY_COMPLAINT);
    expect(guardWrites(raw).sendSceneOneMessage.length).toBe(0); // no arguments to bend
  });
});

/**
 * The scan: outside src/api, every call of a guarded write sits in a click or submit handler, in a function on the short
 * list below (each one is only invoked from such handlers - checked too), or is the named exception.
 */
describe('gesture guard (where the writes are called from)', () => {
  it('no element that names an action listens to both click and keydown (Space on a button fires both)', () => {
    const bad: string[] = [];
    for (const f of files)
      for (const m of source(f).matchAll(/<(\w+)\b[^<>]*?data-action=[^<>]*?>/gs))
        if (/\bonClick=/.test(m[0]) && /\bonKeyDown=/.test(m[0])) bad.push(`${f}: <${m[1]}>`);
    expect(bad).toEqual([]);
    expect(files.some((f) => /data-action=/.test(source(f)))).toBe(true);
  });

  it('no handler that writes is a submit handler', () => {
    const bad = files.filter((f) => /onSubmit=\{[^}]*(withGesture|api\.|send\(|act\()/s.test(source(f)));
    expect(bad).toEqual([]);
  });

  // Every source file outside src/api, as text (Vite's raw import: no Node APIs needed).
  const SOURCES = import.meta.glob(['../src/**/*.ts', '../src/**/*.tsx', '!../src/api/**'], { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
  const files = Object.keys(SOURCES);
  const source = (p: string) => SOURCES[p]!;
  const WRITES = ['approve', 'reject', 'withdraw', 'takeBack', 'meanwhile', 'tamper', 'breakTrick', 'breakReveal', 'reset', 'chat', 'fileComplaint'];
  const CALL = new RegExp(`\\bapi\\.(${WRITES.join('|')})\\(`, 'g');
  /** Functions that wrap a write; each is invoked only from onClick/onKeyDown handlers (or another of these) - never onSubmit. */
  const HANDLERS: Record<string, RegExp> = {
    send: /\bsend\(/, // ChatWidget: the Send form and the chips
    setupWaiting: /actions\.setupWaiting\(/, trick: /actions\.trick\(/, reveal: /actions\.reveal\(/, tamper: /actions\.tamper\(/, // break-it
    reset: /\breset\(/, // the sandbox hook's Reset/Replay: doReset / restart
    doReset: /\bdoReset\(/, restart: /\brestart\(/, // App: handed to the Reset / Replay buttons as props (checked below)
    act: /\bact\(/, // ApprovalWindow: runs the decision passed from a button
  };
  const DEF = /(?:const|let)\s+(\w+)\s*=\s*(?:useCallback\()?\s*(?:async\s*)?\(|^\s*(\w+):\s*(?:async\s*)?\(/;
  const HANDLER_ATTR = /\bon(Click|KeyDown)=\{/; // never onSubmit: a script's requestSubmit() is a trusted submit

  /** The innermost thing around position i: a click/submit attribute, or a named function definition. */
  function enclosing(text: string, i: number): string {
    const lines = text.slice(0, i).split('\n').reverse();
    for (const line of lines) {
      if (HANDLER_ATTR.test(line)) return 'handler';
      const m = DEF.exec(line);
      if (m) return m[1] ?? m[2]!;
    }
    return '?';
  }

  it('the scan sees the app (not vacuous), and would catch a write in an effect', () => {
    expect(files.length).toBeGreaterThan(20);
    // Decisions are Vetoable's own windows now (their own click-only guard); the sandbox's writes are the shop's and break-it's.
    expect(files.flatMap((f) => [...source(f).matchAll(CALL)]).length).toBeGreaterThanOrEqual(8);
    const effect = "useEffect(() => {\n  void api.approve(cs.id, 'nora', 1);\n}, [cs]);";
    expect(enclosing(effect, effect.indexOf('api.approve'))).toBe('?');
  });

  it('every guarded write is called from a click/submit handler or a listed wrapper', () => {
    const bad: string[] = [];
    for (const f of files) {
      const text = source(f);
      for (const m of text.matchAll(CALL)) {
        const where = enclosing(text, m.index!);
        if (where !== 'handler' && !(where in HANDLERS)) bad.push(`${f}: api.${m[1]} in ${where}`);
      }
    }
    expect(bad).toEqual([]);
  });

  it('every listed wrapper is invoked only from click/submit handlers, another wrapper, or the hook that returns it', () => {
    const bad: string[] = [];
    for (const f of files) {
      const text = source(f);
      for (const [name, use] of Object.entries(HANDLERS)) {
        const re = new RegExp(use.source, 'g');
        for (const m of text.matchAll(re)) {
          const where = enclosing(text, m.index!);
          const definition = text.slice(Math.max(0, m.index! - 60), m.index!).match(new RegExp(`(const|let)\\s+${name}\\s*=|${name}:\\s*$`));
          if (where !== 'handler' && !(where in HANDLERS) && where !== name && !definition) bad.push(`${f}: ${name}() in ${where}`);
        }
      }
    }
    expect(bad).toEqual([]);
  });

  it('Reset and Replay reach the server only from buttons: the props carrying them are used in click handlers only', () => {
    const bad: string[] = [];
    const REF = /\b(doReset|restart|onReset|onReplay|onRestart)\b/g;
    for (const f of files) {
      const text = source(f);
      for (const m of text.matchAll(REF)) {
        const line = text.slice(text.lastIndexOf('\n', m.index!) + 1, text.indexOf('\n', m.index!));
        if (/^\s*(const|let)\s|function\s|^\s*\w+[,?]?\s*$|^\s*\w+\??: \(\) =>|\{ initial, onReplay|\{ onReplay, onReset \}/.test(line)) continue; // definitions and types
        if (/\bon(Click|KeyDown|Reset|Replay|Restart)=\{/.test(line) || enclosing(text, m.index!) === 'handler') continue;
        // Inside a function handed on as onReset/onReplay (itself checked here): FreePlay's Reset clears its scene, then resets.
        const before = text.slice(0, m.index!).split('\n').reverse().find((l) => DEF.test(l) || /\bon(Click|KeyDown|Reset|Replay|Restart)=\{/.test(l)) ?? '';
        if (/\bon(Reset|Replay|Restart)=\{/.test(before)) continue;
        bad.push(`${f}: ${m[1]} in "${line.trim()}"`);
      }
    }
    expect(bad).toEqual([]);
  });

  it('nothing outside src/api calls request() on an API', () => {
    expect(files.filter((f) => /\bapi\.request\b/.test(source(f)))).toEqual([]);
  });

  it('the exception is used once, by the scene-1 autoplay only', () => {
    const uses = files.flatMap((f) => [...source(f).matchAll(/sendSceneOneMessage\(/g)].map(() => f));
    expect(uses.map((f) => f.split(/[\\/]/).pop())).toEqual(['ChatWidget.tsx']);
  });
});
