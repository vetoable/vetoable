/// <reference types="vitest/config" />
import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';

// The SPA is served from the same origin as the sandbox host in production
// (wwwroot of the container). In dev, Vite proxies the API to the host.
export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, '.', '');
  const target = env.VITE_PROXY_TARGET || 'http://localhost:5080';
  const proxy = {
    '/sandbox': { target, changeOrigin: false, ws: false },
    '/vetoable': { target, changeOrigin: false },
  };
  // The library's windows, from the repository's own source (web/packages): the sandbox shows the shipped windows, not
  // copies. Lit is the sandbox's own dependency, so the library's imports of it resolve here (dedupe).
  const lib = (p: string) => decodeURIComponent(new URL(`../../../web/packages/${p}`, import.meta.url).pathname);
  return {
    plugins: [react()],
    resolve: {
      alias: { '@vetoable/elements': lib('elements/src/index.ts'), '@vetoable/client': lib('client/src/index.ts') },
      dedupe: ['lit', 'lit-html', 'lit-element', '@lit/reactive-element'],
    },
    server: { proxy },
    preview: { proxy },
    build: {
      target: 'es2022',
      sourcemap: true,
      rolldownOptions: {
        output: {
          // React lives in its own chunk so the forbidden-words scan can
          // look only at our own UI strings.
          codeSplitting: {
            // The library's windows (web/packages) get their own chunk too: their words are the library's (its own catalogs and
            // tests), the scan reads the sandbox's.
            groups: [
              { debugName: 'vetoable', name: (id: string) => (id.includes('/web/packages/') ? 'vetoable' : null) },
              { debugName: 'vendor', name: (id: string) => (id.includes('node_modules') ? 'vendor' : null) },
            ],
          },
        },
      },
    },
    test: {
      environment: 'jsdom',
      globals: true,
      setupFiles: ['./tests/setup.ts'],
      include: ['tests/**/*.test.{ts,tsx}'],
      css: false,
      // The CI gate (review A4): at least 80% of lines, branches, functions and statements of the app's own code.
      // Not counted: main.tsx (bootstrap) and api/mock.ts (the in-browser test double; it has its own tests).
      coverage: {
        provider: 'v8',
        include: ['src/**'],
        exclude: ['src/main.tsx', 'src/api/mock.ts', 'src/api/mock/**'],
        reporter: ['text-summary', 'text', 'lcov'],
        thresholds: { lines: 80, branches: 80, functions: 80, statements: 80 },
      },
    },
  };
});
