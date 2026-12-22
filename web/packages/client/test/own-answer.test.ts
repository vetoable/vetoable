// The cache by (id, version) and the change's own answer (sandbox QA pass 6, P2-P3): a list item of the same version
// takes only the rights from it; a newer version always wins; the own answer replaces a list copy.
import { describe, expect, it } from 'vitest';
import { ChangeCache } from '../src/cache.js';
import { normalizeChange } from '../src/normalize.js';
import { VetoableClient } from '../src/client.js';
import { ID, asListItem, fakeServer, wireChange } from './fixtures.js';

const own = (over = {}) => normalizeChange(wireChange({ outOfDate: true, ...over }), 'own');
const item = (over = {}) => normalizeChange(asListItem(wireChange(over)));

describe('own answer and list items in the cache', () => {
  it('normalize says which it is; anything but own is a list item', () => {
    expect(own().detail).toBe('own');
    expect(item().detail).toBe('list');
    expect(normalizeChange(wireChange(), 3 as never).detail).toBe('list');
  });

  it('a list item of the same version keeps the own answer, taking its rights; a newer list version replaces it', () => {
    const cache = new ChangeCache();
    const seen: unknown[] = [];
    cache.subscribe(ID, (c) => seen.push(c && [c.detail, c.version, c.can.approve, c.effects[0]!.text, c.outOfDate]));
    cache.put(own());
    expect(cache.put(item())).toMatchObject({ detail: 'own', outOfDate: true });
    expect(seen).toHaveLength(1); // nothing new: no listener call
    cache.put(item({ canApprove: false }));
    expect(cache.get(ID)).toMatchObject({ detail: 'own', outOfDate: true, can: { approve: false } });
    cache.put(item({ version: 2 }));
    expect(cache.get(ID)).toMatchObject({ detail: 'list', version: 2, outOfDate: false });
    cache.put(normalizeChange(wireChange({ version: 2 }), 'own'));
    expect(cache.get(ID)!.detail).toBe('own');
    expect(seen).toEqual([
      ['own', 1, true, 'Email to Laurence Lebihan: your refund of $49.90 is on its way', true],
      ['own', 1, false, 'Email to Laurence Lebihan: your refund of $49.90 is on its way', true],
      ['list', 2, true, 'email', false],
      ['own', 2, true, 'Email to Laurence Lebihan: your refund of $49.90 is on its way', false],
    ]);
  });

  it('the client: GET by id is own, a list page is items and does not replace it', async () => {
    const server = fakeServer([wireChange()]);
    const c = new VetoableClient({ fetch: server.fetch, pollMs: 3_600_000 });
    expect((await c.listChangeSets()).items[0]!.detail).toBe('list');
    expect((await c.getChangeSet(ID)).detail).toBe('own');
    expect((await c.listChangeSets()).items[0]!.detail).toBe('own');
    c.close();
  });
});
