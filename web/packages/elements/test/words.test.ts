// U7: no version-control words reach a person. Reads the catalog and every string literal of the windows' sources
// (the successor of the sandbox's scan-forbidden.mjs, run on the sources instead of the built chunks).
import { describe, expect, it } from 'vitest';
import { en } from '../src/messages.js';

const FORBIDDEN = /\b(branch(es)?|merged?|merging|commits?|committed|pull request|rebase|checkout)\b/i;
const sources = import.meta.glob('../src/**/*.ts', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
const literal = /'(?:[^'\\\n]|\\.)*'|`(?:[^`\\]|\\.)*`/g;

describe('the words the windows show', () => {
  it.each(Object.entries(en))('%s', (_, value) => {
    expect(value).not.toMatch(FORBIDDEN);
  });

  it('no string literal in the sources uses them either', () => {
    const hits: string[] = [];
    for (const [file, src] of Object.entries(sources)) {
      // Comments are for developers; only literals can reach the screen.
      const code = src.replace(/^\s*\/\/.*$/gm, '').replace(/\/\*[\s\S]*?\*\//g, '');
      for (const m of code.matchAll(literal)) if (FORBIDDEN.test(m[0])) hits.push(`${file}: ${m[0].slice(0, 80)}`);
    }
    expect(Object.keys(sources).length).toBeGreaterThan(4);
    expect(hits).toEqual([]);
  });

  it('the scan would catch one', () => {
    expect('Merge the branch').toMatch(FORBIDDEN);
    expect('Approved and applied').not.toMatch(FORBIDDEN);
  });
});
