// AuditEntryView.masked (ADR 0016 §16): the server's safety net replaced sensitive values in a non-auditor's payload, so
// the entry's hash is the stored one's and cannot be recomputed from what the person got. The windows show such an entry
// as "Hidden for you", never hash any entry themselves, and take the chain's state from GET /audit/verify alone.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableAudit } from '../src/audit/vetoable-audit.js';
import type { VetoableRecordHistory } from '../src/records/vetoable-record-history.js';
import { $, $$, ID2, json, mount, text, until } from './helpers.js';
import { auditEntry, verifyOk } from '../../client/test/records-fixtures.js';
import { wireChange } from '../../client/test/fixtures.js';

const MASKED = { masked: true, payloadJson: '{"Email":"***"}', hash: 'storedhash0000000000' };
const requests: { url: URL; method: string; body: unknown }[] = [];

function server(entries: unknown[]) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const url = new URL(String(i), location.href);
      if (url.pathname.includes('/audit') || url.pathname.endsWith('/history')) requests.push({ url, method: init?.method ?? 'GET', body: init?.body });
      if (url.pathname === '/vetoable/audit') return json({ items: entries, next: null });
      if (url.pathname.endsWith('/audit/verify')) return json(verifyOk(entries.length));
      if (url.pathname.endsWith('/history')) return json({ items: [{ change: wireChange({ id: ID2, status: 'Applied', canApprove: false, version: 3 }), audit: entries }], next: null });
      return inner(i, init);
    }) as typeof fetch;
}

const fingerprints = (el: Element) => $$(el, '[part=journal-entry]').map((li) => (li.querySelector('.seq [title]') as HTMLElement | null)?.title ?? null);

afterEach(() => {
  document.body.replaceChildren();
  requests.length = 0;
  vi.restoreAllMocks();
});

describe('a masked audit entry', () => {
  it('<vetoable-audit>: says "Hidden for you" instead of a fingerprint; its state comes from the server verify only', async () => {
    const digest = vi.spyOn(crypto.subtle, 'digest');
    const entries = [auditEntry(2, 'Proposed', { changeSetId: ID2 }), auditEntry(3, 'Approved', { changeSetId: ID2, ...MASKED })];
    const { el } = await mount<VetoableAudit>('<vetoable-audit></vetoable-audit>', [], { wrap: server(entries) });
    await until(() => $$(el, '[part=journal-entry]').length === 2);
    const [plain, hidden] = $$(el, '[part=journal-entry]');
    expect(plain!.dataset.masked).toBeUndefined();
    expect(text(plain)).toContain('fingerprint aaaaaaaa');
    expect(hidden!.dataset.masked).toBe('yes');
    expect(text(hidden!.querySelector('[part=journal-hidden]'))).toBe('Hidden for you');
    // The hidden style: a warn pill (spec §4), not the red of something wrong.
    const look = getComputedStyle(hidden!.querySelector('[part=journal-hidden]')!);
    expect(look.color).toBe('rgb(135, 88, 0)');
    expect(text(hidden)).not.toContain('fingerprint');
    expect(fingerprints(el)).toEqual(['h2aaaaaaaaaaaaaaaaaaaa', null]);

    await userEvent.click($(el, '.tools button')!);
    await until(() => $(el, '[part=verify]'));
    expect(text($(el, '[part=verify]'))).toBe('The log is intact: 2 entries checked.');
    expect($$(el, '[part=journal-entry]').map((li) => li.dataset.state)).toEqual(['ok', 'ok']);
    // Nothing of the entries goes anywhere: the check is one GET with no body, and the browser hashed nothing.
    const verify = requests.filter((r) => r.url.pathname.endsWith('/audit/verify'));
    expect(verify).toHaveLength(1);
    expect(verify[0]).toMatchObject({ method: 'GET', body: undefined });
    expect([...verify[0]!.url.searchParams.keys()].filter((k) => k !== 'changeSet')).toEqual([]);
    expect(digest).not.toHaveBeenCalled();
  });

  it('<vetoable-record-history>: hidden the same way; an unmasked chain still checks intact', async () => {
    const digest = vi.spyOn(crypto.subtle, 'digest');
    const entries = [auditEntry(2, 'Proposed', { changeSetId: ID2, ...MASKED }), auditEntry(3, 'Approved', { changeSetId: ID2 }), auditEntry(4, 'Applied', { changeSetId: ID2 })];
    const { el } = await mount<VetoableRecordHistory>('<vetoable-record-history entity="Order" key="10249"></vetoable-record-history>', [], { wrap: server(entries) });
    await until(() => $$(el, '[part=journal-entry]').length === 3);
    expect($$(el, '[part=journal-hidden]').map(text)).toEqual(['Hidden for you']);
    expect(fingerprints(el)).toEqual([null, 'h3aaaaaaaaaaaaaaaaaaaa', 'h4aaaaaaaaaaaaaaaaaaaa']);
    await userEvent.click($(el, '[part=history-item] button.btn')!);
    await until(() => $(el, '[part=verify]'));
    expect(text($(el, '[part=verify]'))).toBe('The log is intact: 3 entries checked.');
    expect($$(el, '[part=journal-entry]').map((li) => li.dataset.state)).toEqual(['ok', 'ok', 'ok']);
    expect(requests.filter((r) => r.url.pathname.endsWith('/audit/verify')).map((r) => r.url.searchParams.get('changeSet'))).toEqual([ID2]);
    expect(digest).not.toHaveBeenCalled();
  });
});

describe('no window hashes an audit entry', () => {
  const SOURCES = {
    ...(import.meta.glob('../src/**/*.ts', { query: '?raw', import: 'default', eager: true }) as Record<string, string>),
    ...(import.meta.glob('../../client/src/**/*.ts', { query: '?raw', import: 'default', eager: true }) as Record<string, string>),
  };
  const HASHING = /\bcrypto\s*\.\s*subtle\b|\.digest\s*\(|\bsha-?(1|256|384|512)\b|\bcreateHash\s*\(/i;
  const code = (s: string) => s.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/[^\n]*/g, '');

  it('sees the sources, and would catch a hash', () => {
    expect(Object.keys(SOURCES).some((f) => f.endsWith('audit/journal.ts'))).toBe(true);
    expect(Object.keys(SOURCES).some((f) => f.endsWith('client/src/records.ts'))).toBe(true);
    for (const bad of ['await crypto.subtle.digest("SHA-256", b)', "h.digest('hex')", "createHash('sha256')"]) expect(HASHING.test(bad)).toBe(true);
  });

  it('nothing in the client or the elements computes a hash', () => {
    const offenders = Object.entries(SOURCES)
      .filter(([f]) => !f.includes('/generated/'))
      .filter(([, s]) => HASHING.test(code(s)))
      .map(([f]) => f);
    expect(offenders).toEqual([]);
  });
});
