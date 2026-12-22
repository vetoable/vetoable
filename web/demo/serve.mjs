// The demo page's server, no dependencies: serves demo/index.html and the built bundle, and passes /vetoable/* to a
// running Vetoable host (default: samples/NorthwindOps on http://127.0.0.1:5290, started in Development).
//
// DEMO ONLY: NorthwindOps signs a person in by the X-Demo-User header. This server adds it from the "demo-as" cookie the
// page's person switcher sets, so the windows themselves use the default cookie sign-in, exactly as in a real app where
// the app's own session cookie names the person.
//
//   npm run build && npm run demo          then open http://127.0.0.1:5291
//   VETOABLE_HOST=http://127.0.0.1:5290 DEMO_PORT=5291 node demo/serve.mjs
import { createServer, request } from 'node:http';
import { readFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';

const host = new URL(process.env.VETOABLE_HOST ?? 'http://127.0.0.1:5290');
const port = Number(process.env.DEMO_PORT ?? 5291);
const here = (p) => fileURLToPath(new URL(p, import.meta.url));
const files = {
  '/': ['index.html', 'text/html; charset=utf-8'],
  '/index.html': ['index.html', 'text/html; charset=utf-8'],
  '/approvals.html': ['approvals.html', 'text/html; charset=utf-8'],
  '/approvals.css': ['approvals.css', 'text/css; charset=utf-8'],
  '/vetoable-elements.js': ['../packages/elements/dist/vetoable-elements.js', 'text/javascript; charset=utf-8'],
  '/vetoable-elements.js.map': ['../packages/elements/dist/vetoable-elements.js.map', 'application/json'],
};
const PEOPLE = new Set(['priya', 'marcus', 'nora', 'sam']);

function person(req) {
  const m = /(?:^|;\s*)demo-as=([a-z]+)/.exec(req.headers.cookie ?? '');
  return m && PEOPLE.has(m[1]) ? m[1] : 'priya';
}

createServer(async (req, res) => {
  const url = new URL(req.url ?? '/', 'http://x');
  if (url.pathname.startsWith('/vetoable/')) {
    const headers = { ...req.headers, host: host.host, 'x-demo-user': person(req) };
    const up = request({ hostname: host.hostname, port: host.port, path: req.url, method: req.method, headers }, (r) => {
      res.writeHead(r.statusCode ?? 502, r.headers);
      r.pipe(res);
    });
    up.on('error', () => {
      res.writeHead(502, { 'Content-Type': 'application/problem+json' });
      res.end(JSON.stringify({ title: 'Host not running', status: 502, detail: `No Vetoable host at ${host.origin}`, code: 'unavailable', traceId: 'demo' }));
    });
    req.pipe(up);
    return;
  }
  const f = files[url.pathname];
  if (!f) {
    res.writeHead(404).end();
    return;
  }
  try {
    res.writeHead(200, { 'Content-Type': f[1], 'Cache-Control': 'no-store' }).end(await readFile(here(f[0])));
  } catch {
    res.writeHead(500, { 'Content-Type': 'text/plain' }).end(`Missing ${f[0]}: run npm run build first.`);
  }
}).listen(port, '127.0.0.1', () => console.log(`demo on http://127.0.0.1:${port} -> Vetoable host ${host.origin}`));
