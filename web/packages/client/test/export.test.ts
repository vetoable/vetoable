// The audit export: streamed into a sink, complete only when every line is whole and the verify line came last; never a
// partial line counted as an entry; for an unfiltered export the entries match what the verify line checked.
import { describe, expect, it } from 'vitest';
import { VetoableClient } from '../src/client.js';
import { ExportTooLarge, memorySink, type ExportSink } from '../src/export.js';
import { problem } from './fixtures.js';
import { auditEntry, verifyOk } from './records-fixtures.js';

const line = (o: unknown) => JSON.stringify(o) + '\n';
const verifyLine = (n: number, upTo = n) => line({ verify: verifyOk(n), upToSeq: upTo });

/** An answer that arrives in these chunks (a cut connection: error after them). */
function streamed(chunks: string[], opts: { error?: boolean } = {}) {
  const calls: URL[] = [];
  const doFetch: typeof globalThis.fetch = (async (i: RequestInfo | URL) => {
    calls.push(new URL(String(i), 'http://127.0.0.1'));
    const enc = new TextEncoder();
    let n = 0;
    return new Response(
      new ReadableStream<Uint8Array>({
        pull(c) {
          if (n < chunks.length) c.enqueue(enc.encode(chunks[n++]!));
          else if (opts.error) c.error(new TypeError('network'));
          else c.close();
        },
      }),
      { headers: { 'Content-Type': 'application/x-ndjson' } },
    );
  }) as typeof globalThis.fetch;
  return { client: new VetoableClient({ fetch: doFetch }), calls };
}

const text = (b: Blob) => b.text();

describe('the audit export', () => {
  it('complete: entries counted, verify and upToSeq read, every byte in the sink as it came', async () => {
    const body = [line(auditEntry(1, 'Proposed')), line(auditEntry(2, 'Approved')), verifyLine(2)];
    // Split mid-line and mid-UTF-8 sequence too.
    const all = body.join('');
    const chunks = [all.slice(0, 7), all.slice(7, 90), all.slice(90)];
    const { client, calls } = streamed(chunks);
    const sink = memorySink();
    const x = await client.exportAudit({}, sink);
    expect(x).toMatchObject({ complete: true, gap: null, entries: 2, upToSeq: 2 });
    expect(x.verify?.intact).toBe(true);
    expect(await text(sink.blob())).toBe(all);
    expect(x.bytes).toBe(new TextEncoder().encode(all).byteLength);
    expect(calls[0]!.pathname).toBe('/vetoable/audit/export');
  });

  it('the last line missing: not complete (no verify line), and the sink is dropped, never closed', async () => {
    const { client } = streamed([line(auditEntry(1, 'Proposed')), line(auditEntry(2, 'Approved'))]);
    let closed = false;
    const sink = Object.assign(memorySink(), { close: () => void (closed = true) });
    expect(await client.exportAudit({}, sink)).toMatchObject({ complete: false, gap: 'no-verify-line', entries: 2, verify: null });
    expect(sink.aborted).toBe(true);
    expect(closed).toBe(false);
  });

  it('a half-written entry line is not counted', async () => {
    const half = line(auditEntry(2, 'Approved')).slice(0, 30);
    const { client } = streamed([line(auditEntry(1, 'Proposed')), half]);
    expect(await client.exportAudit({}, memorySink())).toMatchObject({ complete: false, gap: 'partial-line', entries: 1 });
  });

  it('the connection dropping mid-way: not complete, the sink is aborted', async () => {
    const { client } = streamed([line(auditEntry(1, 'Proposed'))], { error: true });
    const sink = memorySink();
    expect(await client.exportAudit({}, sink)).toMatchObject({ complete: false, gap: 'partial-line', entries: 1 });
    expect(sink.aborted).toBe(true);
  });

  it('a verify line without its final newline is whole; an entry after it is not', async () => {
    const { client } = streamed([line(auditEntry(1, 'Proposed')), verifyLine(1).trimEnd()]);
    expect(await client.exportAudit({}, memorySink())).toMatchObject({ complete: true, entries: 1 });
    const { client: c2 } = streamed([verifyLine(0), line(auditEntry(1, 'Proposed'))]);
    expect(await c2.exportAudit({}, memorySink())).toMatchObject({ complete: false, gap: 'bad-line' });
  });

  it('unfiltered: entries must match what verify checked; a range is not compared', async () => {
    const body = [line(auditEntry(1, 'Proposed')), verifyLine(3)];
    expect(await streamed(body).client.exportAudit({}, memorySink())).toMatchObject({ complete: false, gap: 'count-mismatch', entries: 1 });
    expect(await streamed(body).client.exportAudit({ from: '2026-12-09T00:00:00Z' }, memorySink())).toMatchObject({ complete: true, entries: 1 });
  });

  it('lines that are not entries, or out of order', async () => {
    expect(await streamed(['not json\n', verifyLine(0)]).client.exportAudit({}, memorySink())).toMatchObject({ complete: false, gap: 'bad-line' });
    expect(await streamed([line({ no: 'seq' }), verifyLine(0)]).client.exportAudit({}, memorySink())).toMatchObject({ gap: 'bad-line' });
    const backwards = [line(auditEntry(2, 'Approved')), line(auditEntry(1, 'Proposed')), verifyLine(2)];
    expect(await streamed(backwards).client.exportAudit({}, memorySink())).toMatchObject({ complete: false, gap: 'out-of-order', entries: 2 });
  });

  it('the bounded memory sink stops at its written limit and says too large', async () => {
    const { client } = streamed([line(auditEntry(1, 'Proposed')), line(auditEntry(2, 'Approved')), verifyLine(2)]);
    const sink = memorySink(100);
    expect(await client.exportAudit({}, sink)).toMatchObject({ complete: false, gap: 'too-large' });
    expect(sink.aborted).toBe(true);
    expect(() => memorySink(1).write(new Uint8Array(2))).toThrow(ExportTooLarge);
  });

  it('the file cannot be written (disk full, no permission): sink-failed, not a cut line', async () => {
    let aborted = false;
    const failing: ExportSink = {
      write: (c) => {
        if (c.byteLength > 0) throw new DOMException('disk full', 'QuotaExceededError');
      },
      close() {},
      abort: () => void (aborted = true),
    };
    const { client } = streamed([line(auditEntry(1, 'Proposed')), verifyLine(1)]);
    expect(await client.exportAudit({}, failing)).toMatchObject({ complete: false, gap: 'sink-failed' });
    expect(aborted).toBe(true);
    // Closing the file can fail too (the write is flushed at close).
    const closeFails: ExportSink = { write() {}, close: () => Promise.reject(new DOMException('denied', 'NotAllowedError')), abort() {} };
    const { client: c2 } = streamed([line(auditEntry(1, 'Proposed')), verifyLine(1)]);
    expect(await c2.exportAudit({}, closeFails)).toMatchObject({ complete: false, gap: 'sink-failed' });
  });

  it('refused (403): the sink is aborted, the error is the problem code', async () => {
    let aborted = false;
    const sink: ExportSink = { write() {}, close() {}, abort: () => void (aborted = true) };
    const c = new VetoableClient({ fetch: (async () => problem(403, 'forbidden')) as typeof fetch });
    await expect(c.exportAudit({}, sink)).rejects.toMatchObject({ code: 'forbidden' });
    expect(aborted).toBe(true);
  });

  it('a sink is written chunk by chunk, before the end (a file can take a large export)', async () => {
    const seen: number[] = [];
    const sink: ExportSink = { write: (c) => void seen.push(c.byteLength), close() {} };
    const { client } = streamed([line(auditEntry(1, 'Proposed')), line(auditEntry(2, 'Approved')), verifyLine(2)]);
    await client.exportAudit({}, sink);
    expect(seen.length).toBe(3);
  });
});
