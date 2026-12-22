import { afterEach } from 'vitest';
import { cleanup } from '@testing-library/react';
import { trustForTests } from '../src/api/gesture';

/**
 * jsdom cannot make trusted events. An event a test fires at the page (fireEvent: a person's click, key or submit) is
 * marked as a person's - in test builds only (api/gesture.ts). Code that runs without such an event (an effect, a timer,
 * a later await) has none, so the guard is really exercised.
 */
for (const type of ['click', 'submit', 'keydown'])
  window.addEventListener(type, (e) => trustForTests(e), { capture: true });

afterEach(() => {
  cleanup();
  localStorage.clear();
  sessionStorage.clear();
});
