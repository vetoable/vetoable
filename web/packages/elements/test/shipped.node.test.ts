// ADR 0016 §17: the bundle Vetoable.AspNetCore serves is the build of these sources. Builds the windows afresh - in its
// own process, exactly as `npm run build` does - into a temporary folder and compares with
// src/Vetoable.AspNetCore/ui/vetoable-elements.js; run `npm run build` in web/ to update it.
// Also: the bundle never evaluates code from strings, so a strict CSP (script-src 'self') does not block it.
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { afterAll, expect, it } from 'vitest';
// @ts-expect-error: a plain .mjs script, no types
import { shipped, shippedPath } from '../../../scripts/ship-bundle.mjs';

const out = mkdtempSync(join(tmpdir(), 'vetoable-bundle-'));
afterAll(() => rmSync(out, { recursive: true, force: true }));

it('the copy in Vetoable.AspNetCore is the build of the sources', () => {
  const pkg = fileURLToPath(new URL('..', import.meta.url));
  const vite = fileURLToPath(new URL('../../../node_modules/vite/bin/vite.js', import.meta.url));
  execFileSync(process.execPath, [vite, 'build', '--config', 'vite.config.ts', '--outDir', out, '--emptyOutDir', '--logLevel', 'silent'], {
    cwd: pkg,
    env: { ...process.env, NODE_ENV: 'production', VITEST: '', VITEST_MODE: '' },
    stdio: 'pipe',
  });
  const fresh = (shipped as (t: string) => string)(readFileSync(join(out, 'vetoable-elements.js'), 'utf8'));
  const committed = readFileSync(shippedPath as string, 'utf8');
  const hint = 'run `npm run build` in web/ and commit src/Vetoable.AspNetCore/ui/vetoable-elements.js';
  expect(committed.length, hint).toBe(fresh.length);
  expect(committed === fresh, hint).toBe(true);
  expect(committed).not.toMatch(/sourceMappingURL/);
}, 120_000);

it('the bundle evaluates no code from strings (CSP script-src without unsafe-eval)', () => {
  const committed = readFileSync(shippedPath as string, 'utf8');
  expect(committed).not.toMatch(/\beval\s*\(|new\s+Function\s*\(|setTimeout\s*\(\s*['"`]/);
});
