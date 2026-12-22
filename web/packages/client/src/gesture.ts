// Rule U10: a window never writes on its own. Carried over from the sandbox (api/gesture.ts, retro §9-10) with both gaps
// of retro §10 closed:
//  - Deny by default: everything on the client needs a gesture except an explicit list of reads (READS). A method added
//    later is protected without anyone remembering to protect it.
//  - The gesture is bound to the action: a click or key handler runs the write inside withGesture(event, ...). The event
//    must be trusted (a person's input, never dispatchEvent or element.click()) and be a click or Enter/Space - never a
//    submit: form.requestSubmit() from a script, or a script's click on a submit button, makes the browser fire a submit
//    marked isTrusted, so a submit cannot tell a person from a script (found 09.12, chat review). A key counts only on a
//    field (a chat box, a reason): on a button, Enter and Space already arrive as its click. The element
//    the handler sits on must name the action in data-action; and the event authorizes one write only. A write after an
//    await, from a lifecycle callback, a timer, or a later click on another button is refused.
// A keyboard shortcut (design: the windows' visual spec, check 6) is the one other gesture, and a strict one: the window's
// key handler names the button it presses (withShortcut), and the write is authorized only when the trusted keydown is
// that button's own key (data-key), not held down (repeat), without Ctrl/Alt/Meta, not typed into a text field, and the
// button is inside the element whose handler caught the key - the window or card that has the focus.
// There is no test switch: tests drive a real browser, whose input events are trusted.
import type { VetoableClient } from './client.js';

/** The members that change nothing a person decides: free. */
export const READS = [
  'changes', // a frozen read-only view (get, isGone): no cache writer
  'baseUrl',
  'readOnly',
  'connection',
  'meta',
  'listChangeSets',
  'getChangeSet',
  'recordSummary',
  'recordHistory',
  'listChatMessages',
  'listConversations',
  'listQuestions',
  'onQuestion',
  'getReviewRecord',
  'getSettings',
  'listAgents',
  'getAgentView',
  'listAgentRuns',
  'getAgentRun',
  'listAudit',
  'verifyAudit',
  'exportAudit',
  'watch',
  'onListsChanged',
  'onConnection',
  'refreshAll',
  'close',
] as const satisfies readonly (keyof VetoableClient)[];

/** The writes and the data-action that names each one on its button. */
export type WriteAction = Exclude<keyof VetoableClient, (typeof READS)[number]>;

export class NoGestureError extends Error {
  readonly code = 'gesture-required';
  constructor(
    readonly action: string,
    readonly why: string,
  ) {
    super(`"${action}" needs a person's click on its own button (${why}); a Vetoable window never does it on its own.`);
    this.name = 'NoGestureError';
  }
}

interface Gesture {
  event: Event;
  element: Element | null;
  /** Set by withShortcut: the element whose key handler caught the keydown (the window or card with the focus). */
  scope?: Element | null;
}
let current: Gesture | null = null;
const spent = new WeakSet<Event>();

/**
 * Runs an event handler's body with its event as the gesture. A write called synchronously inside it (before the first
 * await) is authorized: one write per event, and only the action that the handler's element names in data-action.
 */
export function withGesture<T>(event: Event, body: () => T, shortcut?: Element): T {
  const previous = current;
  const at = event.currentTarget instanceof Element ? event.currentTarget : null;
  // A shortcut: the key handler's element is the scope, the button it presses is the element (see withShortcut).
  current = shortcut ? { event, element: shortcut, scope: at } : { event, element: at };
  try {
    return body();
  } finally {
    current = previous;
  }
}

/**
 * Runs a keyboard shortcut's body: the keydown caught by a window's or card's handler presses `button`. A write inside it
 * is authorized only by that button's own data-key (see authorize).
 */
export function withShortcut<T>(event: KeyboardEvent, button: Element, body: () => T): T {
  return withGesture(event, body, button);
}

/** Typing, not a shortcut: a text field, a textarea, a select or anything editable. */
function typing(e: Event): boolean {
  const t = e.composedPath()[0];
  if (!(t instanceof Element)) return false;
  if (t instanceof HTMLTextAreaElement || t instanceof HTMLSelectElement) return true;
  if (t instanceof HTMLInputElement) return !['button', 'checkbox', 'radio', 'submit', 'reset'].includes(t.type);
  return t instanceof HTMLElement && t.isContentEditable;
}

/** Throws NoGestureError unless the gesture being handled authorizes this action now; spends it. */
export function authorize(action: string): void {
  const g = current;
  if (!g) throw new NoGestureError(action, 'no click or key press is being handled');
  const e = g.event;
  if (spent.has(e)) throw new NoGestureError(action, 'that click already did something');
  if (!e.isTrusted) throw new NoGestureError(action, 'the event did not come from a person');
  const key = typeof KeyboardEvent !== 'undefined' && e instanceof KeyboardEvent ? e : null;
  if (g.scope !== undefined) shortcut(action, g, key);
  else {
    if (!(e.type === 'click' || (e.type === 'keydown' && (key?.key === 'Enter' || key?.key === ' '))))
      throw new NoGestureError(action, `a ${e.type} is not a click`);
    // Enter or Space on a button already arrive as its trusted click: a key handler on it would write twice per press.
    if (e.type === 'keydown' && g.element?.localName === 'button') throw new NoGestureError(action, 'a key on a button arrives as its click');
  }
  const named = (g.element?.getAttribute('data-action') ?? '').split(/\s+/);
  if (!named.includes(action)) throw new NoGestureError(action, "the element clicked is not this action's");
  spent.add(e);
}

/** The rules of a shortcut (withShortcut); each has its test and its mutant. */
function shortcut(action: string, g: Gesture, e: KeyboardEvent | null): void {
  if (!e || e.type !== 'keydown') throw new NoGestureError(action, 'a shortcut is a key press');
  if (e.repeat) throw new NoGestureError(action, 'a key held down repeats');
  if (e.ctrlKey || e.altKey || e.metaKey) throw new NoGestureError(action, 'a shortcut has no Ctrl, Alt or Cmd');
  if (typing(e)) throw new NoGestureError(action, 'a key typed into a field is text');
  const own = (g.element?.getAttribute('data-key') ?? '').toLowerCase();
  if (!own || own !== e.key.toLowerCase()) throw new NoGestureError(action, "that key is not this button's");
  if (!g.scope || !g.element || !g.scope.contains(g.element)) throw new NoGestureError(action, 'the button is not in the window that has the focus');
  if (g.element instanceof HTMLButtonElement && g.element.disabled) throw new NoGestureError(action, 'the button is disabled');
}

/** What the windows hold: the client, every member outside READS needing a bound gesture. */
export type GuardedClient = VetoableClient;

export function guardWrites(client: VetoableClient): GuardedClient {
  const reads = new Set<string>(READS);
  return new Proxy(client, {
    get(target, prop) {
      if (typeof prop !== 'string') return undefined;
      const value = Reflect.get(target, prop, target) as unknown;
      if (reads.has(prop)) return typeof value === 'function' ? (value as (...a: unknown[]) => unknown).bind(target) : value;
      if (typeof value !== 'function') return undefined; // no state leaks around the guard
      return (...args: unknown[]) => {
        try {
          if (target.readOnly) throw new NoGestureError(prop, 'this is a read-only view');
          authorize(prop);
        } catch (e) {
          return Promise.reject(e);
        }
        return (value as (...a: unknown[]) => unknown).apply(target, args);
      };
    },
    set: () => false,
    defineProperty: () => false,
    // The prototype's methods would run with the guard as `this`, which has none of the client's private fields; hide
    // the prototype anyway, so nothing reaches for it.
    getPrototypeOf: () => null,
  });
}
