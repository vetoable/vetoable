// Unit, contract and component tests. Everything that touches the DOM runs in real Chromium (design §14: Vitest browser
// mode), so input events are trusted exactly as a person's are - the gesture guard has no test switch. The node project
// only regenerates the OpenAPI types and compares them with the committed file (U6).
import { fileURLToPath } from 'node:url';
import { playwright } from '@vitest/browser-playwright';
import { defineConfig } from 'vitest/config';

const here = (p: string) => fileURLToPath(new URL(p, import.meta.url));

export default defineConfig({
  resolve: { alias: { '@vetoable/client': here('./packages/client/src/index.ts'), '@vetoable/elements': here('./packages/elements/src/index.ts') } },
  server: { fs: { allow: [here('..')] } },
  test: {
    coverage: {
      provider: 'istanbul',
      include: ['packages/*/src/**/*.ts'],
      exclude: ['**/generated/**', '**/index.ts'],
      reporter: ['text-summary', 'text'],
      thresholds: { lines: 80, statements: 80, functions: 80, branches: 80 },
    },
    projects: [
      { extends: true, test: { name: 'node', environment: 'node', include: ['packages/**/test/**/*.node.test.ts'] } },
      {
        extends: true,
        test: {
          name: 'browser',
          include: ['packages/**/test/**/*.test.ts'],
          exclude: ['**/*.node.test.ts', '**/node_modules/**'],
          browser: { enabled: true, provider: playwright(), headless: true, screenshotFailures: false, instances: [{ browser: 'chromium' }] },
        },
      },
    ],
  },
});
