// Picks the implementation: the real HTTP client by default, the in-browser
// fake with ?mock=1 or VITE_MOCK=1. The mock is loaded lazily so it is not in
// the main chunk of a live build.
import { HttpSandboxApi, type HttpClientOptions } from './client';
import type { SandboxApi } from './types';

export * from './types';
export { ApiError, HttpSandboxApi, SLOW_DOWN, SERVER_BROKE } from './client';
export { endpoints } from './endpoints';

/**
 * Mock mode exists only in dev and test builds (vite dev, vitest, or a build with VITE_ALLOW_MOCK=1 for the E2E run).
 * A production build ignores ?mock=1 and does not even contain the mock: a shared link always shows the real server.
 */
export const MOCK_ALLOWED: boolean = !import.meta.env.PROD || import.meta.env.VITE_ALLOW_MOCK === '1';

export function wantsMock(search: string = typeof location === 'undefined' ? '' : location.search): boolean {
  if (!MOCK_ALLOWED) return false;
  const q = new URLSearchParams(search).get('mock');
  if (q === '1' || q === 'true') return true;
  if (q === '0' || q === 'false') return false;
  return import.meta.env.VITE_MOCK === '1' || import.meta.env.VITE_MOCK === 'true';
}

export async function createApi(opts: HttpClientOptions = {}): Promise<SandboxApi> {
  if (MOCK_ALLOWED && wantsMock()) {
    const { MockSandboxApi } = await import('./mock');
    return new MockSandboxApi();
  }
  return new HttpSandboxApi(opts);
}
