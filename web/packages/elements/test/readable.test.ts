// Sandbox QA pass 6, P12: a tool's raw answer is readable - no \n, \" or \u escapes on screen - and still every value
// exactly as sent (numbers as written, strings' own characters); the exact bytes stay one fold below.
import { describe, expect, it } from 'vitest';
import { readable } from '../src/readable.js';

// describe_model answers a JSON string holding markdown; describe_entity a JSON object full of nulls.
const MODEL = JSON.stringify("# Shop\n\nEntities:\n- `Order` (\"the order\")\n```\nrefunds.issue\n```\nCafé ✓");
const ENTITY = '{"name":"Order","fields":[{"name":"Total","type":"money","description":null,"maxLength":null,"example":612.30}],"keys":[],"meta":{}}';

describe('readable raw answers (P12)', () => {
  it('a JSON string is shown as its text: real lines, quotes and backticks, no escapes', () => {
    const shown = readable(MODEL);
    expect(shown).toBe("# Shop\n\nEntities:\n- `Order` (\"the order\")\n```\nrefunds.issue\n```\nCafé ✓");
    expect(shown).not.toMatch(/\\[n"u]/);
  });

  it('a JSON object is laid out one value per line, numbers as written, nulls left out, empty ones kept short', () => {
    expect(readable(ENTITY)).toBe(
      [
        '{',
        '  "name": "Order",',
        '  "fields": [',
        '    {',
        '      "name": "Total",',
        '      "type": "money",',
        '      "example": 612.30',
        '    }',
        '  ],',
        '  "keys": [],',
        '  "meta": {}',
        '}',
      ].join('\n'),
    );
  });

  it('strings inside an object lose their escapes too; braces and commas inside strings are not layout', () => {
    expect(readable('{"note":"a \\"b\\"\\nc, {d}","x":[1, 2]}')).toBe('{\n  "note": "a "b"\nc, {d}",\n  "x": [\n    1,\n    2\n  ]\n}');
  });

  it('only the layout changes and nulls go: every other token is the one sent', () => {
    const squash = (s: string) => s.replace(/\s+/g, '');
    const noNulls = '{"a":1.50,"b":"x y","c":[null,{"d":null}],"e":true}';
    expect(squash(readable(noNulls))).toBe('{"a":1.50,"b":"xy","c":[null,{}],"e":true}');
    expect(readable('{"only":null}')).toBe('{}');
  });

  it('text that is not JSON is shown as it came; nothing is nothing', () => {
    expect(readable('Order 10249: no such order')).toBe('Order 10249: no such order');
    expect(readable('{"cut":')).toBe('{"cut":');
    expect(readable(null)).toBe('');
  });
});
