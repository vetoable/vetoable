// The demo never acts without a person (retro §9, §10). The app only ever holds the guarded API (guardWrites):
//  - Everything needs a gesture except an explicit list of reads (READS). A method added later is protected by default.
//  - A gesture is bound to the action: a click or key handler runs the write inside withGesture(event, ...); the event must
//    be trusted (a person's input), a click (a button's Enter/Space arrive as one) or Enter on a field - never a submit: a script's form.requestSubmit(), or its click
//    on a submit button, makes the browser fire a submit marked isTrusted, so a submit cannot tell a person from a script.
//    Its element must name the action (data-action), and it authorizes one write only. A write after an await, from an
//    effect, a timer or a later click elsewhere is refused.
//  - The one exception is named and narrow: sendSceneOneMessage() sends exactly the story's scene-1 customer message, typed
//    in view; it takes no arguments, so it cannot be bent into anything else.
import type { SyntheticEvent } from 'react';
import { STORY_COMPLAINT, STORY_ORDER } from '../copy';
import type { ChatAnswer, SandboxApi } from './types';
import { ApiError, SERVER_BROKE } from './client';

/** The calls that change nothing a person decides: free. Everything else on the API needs a bound gesture. */
export const READS = [
  'mode', 'createSession', 'getState', 'order', 'orderHistory', 'changeset', 'agentRun', 'snippets', 'agentModel', 'changesetForAgent',
  'verify', 'openStream',
] as const satisfies readonly (keyof SandboxApi)[];

/** Never reachable through the guarded API, whatever an implementation has. */
const HIDDEN = new Set(['request', 'st', 'constructor']);

export class NoGestureError extends Error {
  constructor(readonly action: string, readonly why: string) {
    super(`"${action}" needs a person's click on its own button (${why}); the sandbox never does it on its own.`);
    this.name = 'NoGestureError';
  }
}

// Vitest's jsdom cannot make trusted events. In test builds only (a build-time constant: compiled out of production), a
// test setup may mark the events it dispatches as a person's.
const testTrusted = new WeakSet<Event>();
export function trustForTests(e: Event): void {
  if (import.meta.env.MODE === 'test') testTrusted.add(e);
}
const trusted = (e: Event) => e.isTrusted || (import.meta.env.MODE === 'test' && testTrusted.has(e));

interface Gesture {
  event: Event;
  element: Element | null;
}
let current: Gesture | null = null;
const spent = new WeakSet<Event>();

/**
 * Runs a click or key handler's body with its event as the gesture. Writes called synchronously inside it (before the
 * first await) are authorized - one write per event, and only the action its element names in data-action.
 */
export function withGesture<T>(event: SyntheticEvent | Event, body: () => T): T {
  const native = 'nativeEvent' in event ? event.nativeEvent : event;
  const previous = current;
  current = { event: native, element: event.currentTarget instanceof Element ? event.currentTarget : null };
  try {
    return body();
  } finally {
    current = previous;
  }
}

function authorize(action: string): void {
  const g = current;
  if (!g) throw new NoGestureError(action, 'no click or key press is being handled');
  const e = g.event;
  if (spent.has(e)) throw new NoGestureError(action, 'that click already did something');
  if (!trusted(e)) throw new NoGestureError(action, 'the event did not come from a person');
  const key = e instanceof KeyboardEvent ? e.key : null;
  // A button takes its click only: the browser turns Enter/Space on it into a trusted click, so its keydown would be a second
  // gesture for one press. A keydown counts only on other controls, and only Enter (the chat field, the reason field).
  const button = g.element instanceof HTMLButtonElement;
  if (!(e.type === 'click' || (e.type === 'keydown' && key === 'Enter' && !button)))
    throw new NoGestureError(action, e.type === 'keydown' ? `a ${button ? "button's" : ''} key press is not this action's (Enter on a field, or a click)` : `a ${e.type} is not a click`);
  const named = (g.element?.getAttribute('data-action') ?? '').split(/\s+/);
  if (!named.includes(action)) throw new NoGestureError(action, 'the element clicked is not this action\'s');
  spent.add(e);
}

/** What a person reads when an action fails (QA G2): a refused gesture is not "something broke"; its detail goes to the console. */
export const NEEDS_CLICK = 'That needs a click on the button.';
export function errorText(e: unknown, otherwise = SERVER_BROKE): string {
  if (e instanceof NoGestureError) {
    console.warn('[sandbox]', e.message);
    return NEEDS_CLICK;
  }
  return e instanceof ApiError ? e.display : otherwise;
}

/** What the app holds: the API, every non-read needing a bound gesture, plus the one named exception. */
export type VisitorApi = SandboxApi & {
  /** The story's scene-1 customer message, typed in view (README "The story: one source of truth"). No gesture needed. */
  sendSceneOneMessage(): Promise<ChatAnswer>;
};

export function guardWrites(api: SandboxApi): VisitorApi {
  const reads = new Set<string>(READS);
  const sendSceneOneMessage = () => api.chat(STORY_ORDER, STORY_COMPLAINT);
  return new Proxy(api, {
    get(target, prop) {
      if (prop === 'sendSceneOneMessage') return sendSceneOneMessage;
      if (typeof prop !== 'string' || HIDDEN.has(prop)) return undefined;
      const value = Reflect.get(target, prop, target) as unknown;
      if (reads.has(prop)) return typeof value === 'function' ? (value as (...a: unknown[]) => unknown).bind(target) : value;
      if (typeof value !== 'function') return undefined; // no state leaks through the guard
      return (...args: unknown[]) => {
        try {
          authorize(prop);
        } catch (e) {
          return Promise.reject(e);
        }
        return (value as (...a: unknown[]) => unknown).apply(target, args);
      };
    },
    has: (_, prop) => prop === 'sendSceneOneMessage' || (typeof prop === 'string' && !HIDDEN.has(prop) && prop in api),
  }) as VisitorApi;
}
