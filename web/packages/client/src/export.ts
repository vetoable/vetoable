// GET /audit/export: one snapshot of the log as JSON lines, the last line {verify, upToSeq}. The answer
// is streamed: every chunk goes to a sink as it comes (a file the person chose, or a bounded buffer), and only the line
// being read is kept here. The export says whether it is complete - never a partial line counted as an entry - so a
// window can say "Export incomplete" apart from "the log does not check out" (review of badge and history, 09.12).
import type { Core } from './core.js';
import { get, num } from './normalize.js';
import { type AuditVerifyResult } from './shapes.js';
import { endpoints } from './endpoints.js';
import { normalizeVerify } from './records.js';

/** Where the bytes go, as they come. */
export interface ExportSink {
  write(chunk: Uint8Array): void | Promise<void>;
  close(): void | Promise<void>;
  /** The export failed, was refused or is not complete: drop what was written. close() is never called then. */
  abort?(reason: unknown): void | Promise<void>;
}

/** Why an export is not complete. */
export type ExportGap =
  /** The answer ended before the {verify, upToSeq} line. */
  | 'no-verify-line'
  /** A line was cut in the middle (the connection dropped). */
  | 'partial-line'
  /** A line is not an entry: not JSON, or no seq. */
  | 'bad-line'
  /** Entries are not in rising seq order. */
  | 'out-of-order'
  /** Unfiltered: the entries written are not the entries the verify line checked. */
  | 'count-mismatch'
  /** The bounded buffer filled up (no file to stream to): ask for a shorter range. */
  | 'too-large'
  /** The file could not be written or saved (disk full, no permission): nothing to do with the answer. */
  | 'sink-failed';

export interface AuditExport {
  /** Every entry line was whole, the verify line came last, and the counts agree. */
  complete: boolean;
  /** The first reason it is not complete; null when complete. */
  gap: ExportGap | null;
  /** Whole entry lines written. */
  entries: number;
  /** The whole log's verify up to upToSeq; null without the verify line. */
  verify: AuditVerifyResult | null;
  upToSeq: number | null;
  bytes: number;
}

export interface ExportRange {
  from?: string;
  to?: string;
}

export async function exportAudit(core: Core, range: ExportRange, sink: ExportSink): Promise<AuditExport> {
  let body: ReadableStream<Uint8Array>;
  try {
    body = await core.transport.stream(endpoints.exportAudit, { query: { from: range.from, to: range.to } });
  } catch (e) {
    await sink.abort?.(e);
    throw e;
  }
  const result: AuditExport = { complete: false, gap: null, entries: 0, verify: null, upToSeq: null, bytes: 0 };
  const gap = (g: ExportGap) => (result.gap ??= g);
  let lastSeq = -Infinity;
  let pending = '';
  let verifySeen = false;

  const line = (text: string) => {
    if (text.trim() === '') return;
    let j: unknown;
    try {
      j = JSON.parse(text);
    } catch {
      return gap('bad-line');
    }
    if (verifySeen) return gap('bad-line'); // nothing may follow the verify line
    if (get(j, 'verify') !== undefined) {
      verifySeen = true;
      result.verify = normalizeVerify(get(j, 'verify'));
      result.upToSeq = get(j, 'upToSeq') == null ? null : num(get(j, 'upToSeq'));
      return;
    }
    const seq = get(j, 'seq');
    if (typeof seq !== 'number') return gap('bad-line');
    if (seq <= lastSeq) gap('out-of-order');
    lastSeq = seq;
    result.entries++;
  };

  /** The sink's own failure, told apart from the connection's. */
  class SinkFailed extends Error {}
  const write = async (chunk: Uint8Array) => {
    try {
      await sink.write(chunk);
    } catch (e) {
      throw e instanceof ExportTooLarge ? e : new SinkFailed(String(e));
    }
  };

  const decoder = new TextDecoder();
  const reader = body.getReader();
  try {
    for (;;) {
      const { value, done } = await reader.read();
      if (done) break;
      result.bytes += value.byteLength;
      await write(value);
      pending += decoder.decode(value, { stream: true });
      let nl: number;
      while ((nl = pending.indexOf('\n')) >= 0) {
        line(pending.slice(0, nl).replace(/\r$/, ''));
        pending = pending.slice(nl + 1);
      }
    }
    pending += decoder.decode();
  } catch (e) {
    await reader.cancel().catch(() => undefined);
    await Promise.resolve(sink.abort?.(e)).catch(() => undefined);
    // Too large for the buffer, the file failing, or else the connection dropping mid-way.
    gap(e instanceof ExportTooLarge ? 'too-large' : e instanceof SinkFailed ? 'sink-failed' : 'partial-line');
    return result;
  }
  // A last line without its newline is whole only if it is the verify line; an entry cut there is partial.
  if (pending.trim() !== '') {
    let whole = false;
    try {
      whole = get(JSON.parse(pending), 'verify') !== undefined;
    } catch {
      whole = false;
    }
    if (whole) line(pending);
    else gap('partial-line');
  }
  if (!verifySeen) gap('no-verify-line');
  if (verifySeen && !range.from && !range.to && result.verify && result.verify.checked !== result.entries) gap('count-mismatch');
  result.complete = result.gap === null;
  // Only a complete export is committed; anything else is dropped, so nobody keeps a file that looks whole and is not.
  if (result.complete) {
    try {
      await sink.close(); // a file is flushed here: disk full or a lost permission shows now
    } catch (e) {
      await Promise.resolve(sink.abort?.(e)).catch(() => undefined);
      result.complete = false;
      gap('sink-failed');
    }
  } else await Promise.resolve(sink.abort?.(result.gap)).catch(() => undefined);
  return result;
}

/** Thrown by a bounded sink when the export would not fit. */
export class ExportTooLarge extends Error {
  constructor(readonly limit: number) {
    super(`The export is larger than ${limit} bytes; choose a shorter range.`);
    this.name = 'ExportTooLarge';
  }
}

/** The written limit of an export held in memory (where no file can be streamed to): 64 MiB. */
export const MEMORY_EXPORT_LIMIT = 64 * 1024 * 1024;

/** A sink that keeps the bytes in memory up to a limit, for a download made from them afterwards. */
export function memorySink(limit = MEMORY_EXPORT_LIMIT): ExportSink & { blob(): Blob; aborted: boolean } {
  let parts: Uint8Array[] = [];
  let size = 0;
  const sink = {
    aborted: false,
    write(chunk: Uint8Array) {
      size += chunk.byteLength;
      if (size > limit) throw new ExportTooLarge(limit);
      parts.push(chunk);
    },
    close() {},
    abort() {
      sink.aborted = true;
      parts = [];
    },
    blob: () => new Blob(parts as BlobPart[], { type: 'application/x-ndjson' }),
  };
  return sink;
}
