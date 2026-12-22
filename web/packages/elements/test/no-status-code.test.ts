// Sandbox QA pass 6, P14: a person never reads a status code - no "403 ·" before a message, no "HTTP 422" for a
// problem the server sent without words. A support reference (the trace id) is the only code a message may carry.
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import type { VetoableChanges } from '../src/changes/vetoable-changes.js';
import { $, json, mount, problem, text, until, wireChange } from './helpers.js';
import { en } from '../src/messages.js';

afterEach(() => {
  document.body.replaceChildren();
});

const STATUS = /\b[1-5]\d\d\b/;
const withoutReference = (s: string) => s.replace(/Reference: \S+/, '');

/** The approve answer as the test says; everything else as the fake server does. */
const approveAnswers = (answer: () => Response) => (inner: typeof fetch) =>
  (async (i: RequestInfo | URL, init?: RequestInit) => (/\/approve$/.test(new URL(String(i), location.href).pathname) ? answer() : inner(i, init))) as typeof fetch;

describe('no status code in what a person reads (P14)', () => {
  it('no message in the catalog shows a status', () => {
    for (const [key, value] of Object.entries(en)) expect(`${key}: ${value}`).not.toMatch(/\bHTTP\b|\b[45]\d\d\b/);
  });

  it.each([
    [403, 'forbidden', {}],
    [409, 'conflict', {}],
    [422, 'refused', { detail: 'Refunds this large need two people.' }],
    [422, 'refused', { detail: null, title: null }],
    [400, 'bad-request', { detail: null, title: null }],
    [429, 'rate-limited', {}],
    [500, 'server', {}],
    [503, 'unavailable', {}],
    [418, 'teapot', { detail: null, title: null }],
  ])('a refused decision (%i %s) says it in words', async (status, code, extra) => {
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${wireChange().id}"></vetoable-change>`, [wireChange()], {
      wrap: approveAnswers(() => problem(status, code, extra)),
    });
    await until(() => $(el, '[data-action=approve]'));
    await userEvent.click($(el, '[data-action=approve]')!);
    await until(() => $(el, '[role=alert]'));
    const said = text($(el, '[role=alert]'));
    expect(said.length).toBeGreaterThan(10);
    expect(withoutReference(said)).not.toMatch(STATUS);
    expect(said).not.toMatch(/HTTP|·/);
  });

  it('a read that fails, without words from the server, says it in words too', async () => {
    const { el } = await mount<VetoableChanges>('<vetoable-changes></vetoable-changes>', [], {
      wrap: () => (() => Promise.resolve(json({}, { status: 502 }))) as typeof fetch,
    });
    await until(() => $(el, '.alert'));
    expect(withoutReference(text($(el, '.alert')))).not.toMatch(STATUS);
  });
});
