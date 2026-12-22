// Rehearsal 4: a suggestion of the conversation decided shows as one quiet line named by its card, never the model's
// notification turn (raw text and JSON).
import { afterEach, describe, expect, it } from 'vitest';
import type { VetoableChat } from '../src/chat/vetoable-chat.js';
import { $$, ID, json, mount, text, until, wireChange } from './helpers.js';
import { CONV, message, meta, part } from '../../client/test/chat-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
  sessionStorage.clear();
});

const RAW =
  '[Vetoable notification, not a message from the user] The change 228a3759 you proposed is now Applied: {"changeSetId":"228a3759","hasChangesYouCannotSee":true,"effectKinds":["eshop.publish-events"]}';

describe('the chat and the model-only notification', () => {
  it("a decided suggestion is one quiet line in people's words, named by its card; a person's typed text is shown as typed", async () => {
    const wrap = (inner: typeof fetch) =>
      (async (i: RequestInfo | URL, init?: RequestInit) => {
        const u = new URL(String(i), location.href);
        if (u.pathname === '/vetoable/meta') return json(meta());
        if (u.pathname === '/vetoable/agents/chat/conversations') return json({ items: [{ id: CONV }], next: null });
        if (u.pathname.endsWith('/messages'))
          return json({
            items: [
              message('m1', 'me', [part('text', { text: 'Refund the vase' })]),
              message('n1', 'assistant', [part('notice', { text: 'Your suggestion was applied.', changeSetId: ID, status: 'Applied' })]),
              message('m2', 'me', [part('text', { text: RAW })]), // a person who types the old prefix: their words
              message('a1', 'assistant', [part('text', { text: 'The refund was applied.' })]),
            ],
            next: null,
          });
        return inner(i, init);
      }) as typeof fetch;
    const { el } = await mount<VetoableChat>('<vetoable-chat></vetoable-chat>', [wireChange({ status: 'Applied' })], { wrap });
    await until(() => $$(el, '[part=chat-notice]').some((n) => text(n).includes('“')));
    expect($$(el, '[part=chat-notice]').map(text)).toEqual(['Your suggestion “Refund $49.90 · Order 10249” was applied.']);
    expect($$(el, '[data-role=me] [part=chat-text]').map(text)).toContain(RAW); // as typed, whatever it starts with
  });
});
