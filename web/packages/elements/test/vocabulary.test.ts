// One noun, one vocabulary (product map §3, spec §4): "suggestion" is the only noun for what waits for a decision, the
// status in seven words, "Priya · via ✦ Catalog assistant". The catalog and what a person reads never say change,
// proposal, changeset or pending as the noun, nor "waiting · 0/2". "What will change" stays: it is a verb.
import { afterEach, describe, expect, it } from 'vitest';
import { en } from '../src/messages.js';
import type { VetoableConsole } from '../src/console/vetoable-console.js';
import { $, $$, deepText, json, mount, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';

/** The noun in any form, and the old status forms; "will change" / "it changes" are verbs. */
const NOUN = /\b(changes?|proposals?|change ?sets?|pending)\b/gi;
const VERBS = /\b(will change|it changes|to change|nothing has changed)\b/gi;
const OLD_STATUS = /\bwaiting · \d|\b\d+\/\d+\b/;

const nouns = (s: string) => (s.replace(VERBS, '').match(NOUN) ?? []).map((w) => w.toLowerCase());

afterEach(() => document.body.replaceChildren());

describe('the vocabulary', () => {
  it('the catalog: no other noun than suggestion, no "waiting · 0/2"', () => {
    const offenders = Object.entries(en).filter(([, v]) => nouns(String(v)).length > 0 || OLD_STATUS.test(String(v)));
    expect(offenders).toEqual([]);
  });

  it('the seven status words, capitalised, once', () => {
    expect([en['status.waiting.you'], en['status.waiting'], en['status.approved'], en['status.applied'], en['status.rejected'], en['status.withdrawn'], en['status.out-of-date']]).toEqual([
      'Waiting for you',
      'Waiting for others',
      'Approved',
      'Applied',
      'Rejected',
      'Withdrawn',
      'Out of date',
    ]);
    expect(en['status.stale']).toBe('Out of date'); // stale is out of date to people
  });

  it('an audit entry reads in the words of the product, never the code name of its event: a take-back that was asked for, a question', () => {
    expect(en['event.RevertProposed']).toBe('asked to take it back');
    expect([en['event.Asked'], en['event.Answered']]).toEqual(['asked a question', 'got an answer']);
    const events = Object.entries(en).filter(([k]) => k.startsWith('event.'));
    expect(events.filter(([k, v]) => /revert|proposed/i.test(v) || v === k.slice('event.'.length))).toEqual([]);
  });

  it('what a person reads in the console - menu, list, card - says suggestion and "· via"', async () => {
    const two = wireChange({ id: '22222222-2222-4222-8222-222222222222', requiredApprovals: 2, approvals: 0, authorName: 'Priya', authorAgent: 'Catalog assistant' } as never);
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [two], {
      wrap: (inner) => (async (i: RequestInfo | URL, init?: RequestInit) => {
        if (new URL(String(i), location.href).pathname === '/vetoable/meta') return json(meta({ features: { changes: true, chat: true } }));
        return inner(i, init);
      }) as typeof fetch,
    });
    await until(() => {
      const inbox = $(el, 'vetoable-inbox');
      const card = inbox && $(inbox, 'vetoable-change');
      return card && $(card, '[part=title]') && $$(inbox!, '[part=item]').length === 1;
    });
    const read = deepText(el).replace(/\s+/g, ' ');
    expect(nouns(read)).toEqual([]);
    expect(read).not.toMatch(OLD_STATUS);
    expect(deepText($$($(el, 'vetoable-inbox')!, '[part=item]')[0]!).replace(/\s+/g, ' ')).toContain('Priya · via ✦ Catalog assistant'); // the row
    expect(deepText($($($(el, 'vetoable-inbox')!, 'vetoable-change')!, '.meta')!).replace(/\s+/g, ' ')).toContain('Asked by Priya · via ✦ Catalog assistant'); // the card
    expect(read).toContain('1 suggestion waits for you');
  });
});
