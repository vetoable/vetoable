import { describe, expect, it } from 'vitest';
import { recordKey, recordKeyParts } from '../src/keys.js';

describe('record keys (E2: escaped composite format)', () => {
  it.each([
    [['10249'], '10249'],
    [['bob', 'admin'], 'bob,admin'],
    [['a,b', 'c'], 'a\\,b,c'],
    [['back\\slash', ''], 'back\\\\slash,'],
    [['x/y z%'], 'x/y z%'],
  ])('%j <-> %s', (parts, key) => {
    expect(recordKey(...parts)).toBe(key);
    expect(recordKeyParts(key)).toEqual(parts);
  });

  it('a trailing lone backslash is kept', () => {
    expect(recordKeyParts('a\\')).toEqual(['a\\']);
  });
});
