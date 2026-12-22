// U6: the committed types are exactly what openapi-typescript makes of openapi/vetoable.json today. When the spec moves,
// this fails until someone runs `npm run gen` (and the compiler then names the endpoints to add).
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import openapiTS, { astToString } from 'openapi-typescript';
import { expect, it } from 'vitest';

it('src/generated/openapi.ts is up to date with openapi/vetoable.json', async () => {
  const specUrl = new URL('../../../../openapi/vetoable.json', import.meta.url);
  const fresh = astToString(await openapiTS(specUrl));
  const committed = readFileSync(fileURLToPath(new URL('../src/generated/openapi.ts', import.meta.url)), 'utf8');
  const body = (s: string) => s.replace(/^\/\*\*[\s\S]*?\*\/\s*/, '').trim();
  expect(body(committed)).toBe(body(fresh));
});
