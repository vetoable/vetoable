// Where an export's bytes go. Where the browser can (Chromium's File System Access), the person picks a file in the same
// click and every chunk is written to it as it comes: memory stays flat whatever the size. Elsewhere the bytes are kept in
// memory up to MEMORY_EXPORT_LIMIT and saved as a download when the export is complete. An export that is not complete is
// never kept: the file is discarded, the buffer dropped.
import { memorySink, type AuditExport, type ExportSink } from '@vetoable/client';

interface WritableFile {
  write(data: Uint8Array): Promise<void>;
  close(): Promise<void>;
  abort(reason?: unknown): Promise<void>;
}
interface SavePicker {
  showSaveFilePicker?: (opts: { suggestedName: string; types: { description: string; accept: Record<string, string[]> }[] }) => Promise<{
    createWritable(): Promise<WritableFile>;
  }>;
}

export interface ExportTarget {
  sink: ExportSink;
  /** After the export: keep or drop what was written (a download for the memory target). */
  finish(result: AuditExport): void;
}

export function exportName(now = new Date()): string {
  return `vetoable-audit-${now.toISOString().slice(0, 19).replace(/[:T]/g, '-')}.jsonl`;
}

/**
 * Must be called at the start of the click (the picker needs the person's activation). Resolves null when the person
 * cancels the picker.
 */
export async function chooseTarget(win: Window & SavePicker = window, name = exportName()): Promise<ExportTarget | null> {
  if (typeof win.showSaveFilePicker === 'function') {
    let file: WritableFile;
    try {
      const handle = await win.showSaveFilePicker({ suggestedName: name, types: [{ description: 'JSON lines', accept: { 'application/x-ndjson': ['.jsonl'] } }] });
      file = await handle.createWritable();
    } catch {
      return null; // cancelled
    }
    return {
      sink: {
        write: (chunk) => file.write(chunk),
        close: () => file.close(),
        // The client aborts every export that is not complete: the browser then discards the file's new content.
        abort: (reason) => file.abort(reason).catch(() => undefined),
      },
      finish: () => undefined,
    };
  }
  const mem = memorySink();
  return {
    sink: mem,
    finish: (r) => {
      if (!r.complete || mem.aborted) return;
      const url = URL.createObjectURL(mem.blob());
      const a = document.createElement('a');
      a.href = url;
      a.download = name;
      a.rel = 'noopener';
      document.body.append(a);
      a.click();
      a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 10_000);
    },
  };
}
