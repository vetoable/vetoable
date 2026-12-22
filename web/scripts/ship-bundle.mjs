// Puts the windows' bundle into Vetoable.AspNetCore, which serves it with MapVetoableUi() (ADR 0016 §17). The copy drops
// the source-map comment (the map is not served). A test (packages/elements/test/shipped.node.test.ts) fails when the
// copy differs from a fresh build, so the .NET package always carries the windows of its sources.
//   node scripts/ship-bundle.mjs            (run by `npm run build -w @vetoable/elements`)
import { readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

export const built = fileURLToPath(new URL('../packages/elements/dist/vetoable-elements.js', import.meta.url));
export const shippedPath = fileURLToPath(new URL('../../src/Vetoable.AspNetCore/ui/vetoable-elements.js', import.meta.url));

/** The bundle as the library ships it. */
export function shipped(text) {
  return text.replace(/\n?\/\/# sourceMappingURL=[^\n]*\n?$/, '\n');
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  writeFileSync(shippedPath, shipped(readFileSync(built, 'utf8')));
  console.log(`shipped ${shippedPath}`);
}
