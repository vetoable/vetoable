// Scans string literals in our own built chunks (not the React vendor chunk)
// for words that must never reach the screen. Usage: npm run build && npm run scan
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

const FORBIDDEN = ['{{', 'agent:', 'refunds.', 'branch', 'merge', 'commit', 'pull request'];
const dir = 'dist/assets';
// Not scanned: React (vendor) and the library's windows (vetoable: the library's own words, checked by its own tests).
const files = readdirSync(dir).filter((f) => f.endsWith('.js') && !f.startsWith('vendor') && !f.startsWith('vetoable'));
// Allowed: code shown in the code panel (src/snippets.json), where the real
// vetoable.json keys appear on purpose.
let allowed = [];
try {
  const s = JSON.parse(readFileSync('src/snippets.json', 'utf8'));
  allowed = s.flatMap((x) => x.code.split('\n')).flatMap((l) => [l, ...l.split('"')]).filter((x) => x.trim().length > 3);
} catch { /* no snippets yet */ }

const literal = /"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|`(?:[^`\\]|\\.)*`/g;
let bad = 0;
for (const f of files) {
  const src = readFileSync(join(dir, f), 'utf8');
  for (const m of src.matchAll(literal)) {
    const s = m[0];
    for (const w of FORBIDDEN) {
      if (s.toLowerCase().includes(w) && !allowed.some((a) => s.includes(a) && a.toLowerCase().includes(w))) {
        bad++;
        console.log(`${f}: "${w}" in ${s.slice(0, 120)}`);
      }
    }
  }
}
console.log(`scanned ${files.length} chunk(s): ${files.join(', ')}; forbidden hits: ${bad}`);
process.exit(bad ? 1 : 0);
