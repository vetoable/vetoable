// What every window draws the same way (the visual spec v2, §2-3): stage icons and empty-state art from the site's
// "How it works", time, the code chip of a tool call, and the lookup chip that opens to what a tool got back. The icons
// are inline SVG (a <use> of a symbol does not reach into shadow roots), one colour (currentColor = accent), with the
// theme's surface and muted colours inline. They are decoration: aria-hidden; the words next to them say it.
import { css, html, nothing, svg, type SVGTemplateResult, type TemplateResult } from 'lit';
import type { Words } from './change/describe.js';
import { rawBlock, readable } from './readable.js';

export type Stage = 'propose' | 'review' | 'apply' | 'undo';
/** 30x20 in a timeline, 22x15 in a card's header, 16x11 in a pill. */
export type StageSize = 'line' | 'head' | 'pill';
const SIZE: Record<StageSize, [number, number, number]> = { line: [30, 20, 2], head: [22, 15, 2.6], pill: [16, 11, 2.6] };

const STAGE: Record<Stage, SVGTemplateResult> = {
  propose: svg`<path class="i-m" d="M6 58H102"/><circle class="i-ink" cx="22" cy="58" r="3.5"/><path class="i-dash" d="M22 58c16 0 14-32 34-32h14"/><circle class="i-bg" cx="78" cy="26" r="6"/>`,
  review: svg`<path class="i-m" d="M6 58H102"/><path d="M14 58c14 0 12-32 30-32h4"/><circle class="i-bg" cx="54" cy="26" r="6"/><path d="M68 12v30M84 12v30M68 16h16"/><path class="i-m i-dash" d="M90 26h10"/>`,
  apply: svg`<path d="M6 58H102"/><path class="i-m" d="M30 10v26M46 10v26"/><path d="M12 22h46c14 0 14 36 30 36"/><circle class="i-acc" cx="88" cy="58" r="6"/>`,
  undo: svg`<path d="M6 58H102"/><circle class="i-bg" cx="82" cy="58" r="5"/><path class="i-dash" d="M77 54c-6-26-40-26-44 0"/><path d="M27 48l6 7 6-7"/>`,
};

/** A stage icon (decoration: the words beside it say the same). */
export function stageIcon(stage: Stage, size: StageSize): TemplateResult {
  const [w, h, stroke] = SIZE[size];
  return html`<svg class="stage" data-stage=${stage} width=${w} height=${h} viewBox="0 0 108 72" aria-hidden="true" focusable="false"
    fill="none" stroke="currentColor" stroke-width=${stroke} stroke-linecap="round" stroke-linejoin="round"
  >${STAGE[stage]}</svg>`;
}

/** The stage a status sits at: waiting is under review, applied is done, taken back is undone; others have none. */
export function stageOf(status: string): Stage | null {
  if (status === 'waiting' || status === 'proposed' || status === 'approved' || status === 'out-of-date') return 'review';
  if (status === 'applied') return 'apply';
  if (status === 'taken-back') return 'undo';
  return null;
}

const EMPTY = {
  inbox: svg`<circle class="i-wash" cx="150" cy="92" r="78"/><path d="M20 140H260" stroke-width="3"/><path d="M150 52v60M182 52v60M150 60h32"/><circle class="i-bg" cx="110" cy="140" r="7"/><path class="i-m i-dash" d="M40 140h60"/><circle class="i-acc" cx="230" cy="140" r="8"/>`,
  run: svg`<circle class="i-wash" cx="140" cy="90" r="78"/><path d="M20 140H260" stroke-width="3"/><circle class="i-ink" cx="60" cy="140" r="6"/><path class="i-m i-dash" d="M60 140c40 0 36-70 80-70h20"/><rect class="i-bg" x="160" y="48" width="58" height="46" rx="10"/><path class="i-m" d="M172 64h26M172 78h34"/>`,
};

/** An empty state: the line art (216x144, 150x100 when compact), a serif heading and one muted line. */
export function emptyState(kind: keyof typeof EMPTY, heading: string, line: string | null, compact = false): TemplateResult {
  const [w, h] = compact ? [150, 100] : [216, 144];
  return html`<div class="empty-state" part="empty" data-kind=${kind}>
    <svg width=${w} height=${h} viewBox="0 0 280 180" aria-hidden="true" focusable="false"
      fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${EMPTY[kind]}</svg>
    <p class="empty-h">${heading}</p>
    ${line ? html`<p class="empty-l">${line}</p>` : nothing}
  </div>`;
}

const absFmt = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

const clockFmt = new Intl.DateTimeFormat(undefined, { timeStyle: 'short' });

/**
 * Time in a row: absolute ("Dec 9, 2026, 10:00 AM"), relative in lists ("2m", "3h", "4d"), or the clock in a
 * timeline ("10:00 AM"); the full date is its title.
 */
export function time(iso: string | null | undefined, mode: boolean | 'clock' = false, now = Date.now()): TemplateResult | typeof nothing {
  if (!iso) return nothing;
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return nothing;
  const shown = mode === 'clock' ? clockFmt.format(d) : mode ? ago(d.getTime(), now) : absFmt.format(d);
  return html`<time class="time" datetime=${iso} title=${absFmt.format(d)}>${shown}</time>`;
}

export function ago(at: number, now: number): string {
  const s = Math.max(0, Math.round((now - at) / 1000));
  if (s < 60) return 'now';
  if (s < 3600) return `${Math.floor(s / 60)}m`;
  if (s < 86400) return `${Math.floor(s / 3600)}h`;
  return `${Math.floor(s / 86400)}d`;
}

/** The code chip of a tool call: the tool in accent, its argument in ink ("get Order 10249"). */
export function callChip(tool: string, arg: string | null): TemplateResult {
  return html`<code class="call" part="call"><span class="fn">${tool}</span>${arg ? html` <span class="arg">${arg}</span>` : nothing}</code>`;
}

/** A short argument for a call chip: the values of the arguments' JSON, in order ("Order 10249"); else nothing. */
export function callArg(args: string | null): string | null {
  if (!args) return null;
  try {
    const v = JSON.parse(args) as unknown;
    if (v && typeof v === 'object' && !Array.isArray(v)) {
      const parts = Object.values(v as Record<string, unknown>).filter((x) => typeof x === 'string' || typeof x === 'number');
      return parts.length > 0 ? parts.slice(0, 3).join(' ') : null;
    }
  } catch {
    return args.length <= 40 ? args : null;
  }
  return null;
}

/**
 * A lookup chip (§2, C): closed, a pill with the call and its outcome; open, the full width with what was sent and what
 * came back, readable, and the exact bytes one fold further. Always a summary button with focus.
 */
export function lookupChip(w: Words, call: { tool: string; args: string | null; result: string | null; ok: boolean; outcome: string | null; fullStored?: boolean }): TemplateResult {
  return html`<details class="chip" part="lookup">
    <summary>
      <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"><path d="M3 4h10M3 8h10M3 12h6"/></svg>
      ${callChip(call.tool, callArg(call.args))}
      ${call.outcome ? html`<span class="outcome">→ ${call.outcome}</span>` : nothing}
      <span class=${call.ok ? 'ok' : 'no'} aria-label=${w.t(call.ok ? 'lookup.ok' : 'lookup.no')}>${call.ok ? '✓' : '✕'}</span>
    </summary>
    ${call.args ? html`<div class="lookup-part"><p class="eyebrow">${w.t('run.sent')}</p>${rawBlock(w, call.args)}</div>` : nothing}
    ${call.result !== null ? html`<div class="lookup-part"><p class="eyebrow">${w.t('run.exact')}</p>${rawBlock(w, call.result)}${call.fullStored ? html`<p class="muted" part="full-stored">${w.t('run.fullStored')}</p>` : nothing}</div>` : nothing}
  </details>`;
}

/** A tool's answer in a few words for a lookup chip: "6 fields", "3 rows", or nothing. */
export function outcomeOf(w: Words, result: string | null): string | null {
  if (!result) return null;
  try {
    const v = JSON.parse(result) as unknown;
    if (Array.isArray(v)) return w.t(v.length === 1 ? 'lookup.rows.one' : 'lookup.rows', { n: v.length });
    if (v && typeof v === 'object') {
      const n = Object.keys(v).length;
      return w.t(n === 1 ? 'lookup.fields.one' : 'lookup.fields', { n });
    }
  } catch {
    /* not JSON: no outcome */
  }
  return null;
}

export { readable };

export const sharedStyles = css`
  /* The icons' parts by class, not style="" (a strict style-src blocks inline styles; the console sends one). */
  .i-m {
    stroke: var(--_muted);
  }
  .i-dash {
    stroke-dasharray: 4 7;
  }
  .i-ink {
    fill: currentColor;
    stroke: none;
  }
  .i-bg {
    fill: var(--_bg);
    stroke: currentColor;
  }
  .i-acc {
    fill: var(--_accent);
    stroke: none;
  }
  .i-wash {
    fill: var(--_voice-bg);
    stroke: none;
  }
  .stage {
    color: var(--_accent);
    flex: none;
  }
  .empty-state {
    display: grid;
    justify-items: center;
    text-align: center;
    gap: 8px;
    padding: 26px 16px;
    color: var(--_accent);
  }
  .empty-state .empty-h {
    margin: 0;
    font-weight: 400;
    font-size: var(--_empty);
    line-height: 1.25;
    font-family: var(--_voice);
    color: var(--_ink);
  }
  .empty-state .empty-l {
    margin: 0;
    font-size: var(--_sm);
    color: var(--_muted);
    max-width: 30em;
  }
  .call {
    display: inline-flex;
    max-width: 100%;
    flex-wrap: wrap;
    gap: 4px 6px;
    align-items: center;
    padding: 2px 7px;
    border-radius: var(--_radius-code);
    border: 1px solid var(--_line);
    background: var(--_bg);
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    color: var(--_ink);
    overflow-wrap: anywhere;
  }
  .call .fn,
  .call .arg {
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .call .arg {
    flex: 1 1 8ch;
  }
  .call .fn {
    color: var(--_accent);
  }
  details.chip {
    border: 1px solid var(--_line);
    /* Half a single row stays round without stretching around wrapped calls. */
    border-radius: min(var(--_radius-chip), 17px);
    background: var(--_soft);
    font-size: var(--_xs);
    line-height: 1.4;
    max-width: 100%;
  }
  details.chip[open] {
    border-radius: var(--_radius);
    flex-basis: 100%;
  }
  details.chip summary {
    list-style: none;
    cursor: pointer;
    padding: 4px 12px 4px 8px;
    display: flex;
    gap: 8px;
    align-items: center;
    flex-wrap: wrap;
    min-height: 32px;
    border-radius: inherit;
  }
  details.chip summary::-webkit-details-marker {
    display: none;
  }
  details.chip summary > svg {
    color: var(--_muted);
    flex: none;
  }
  details.chip .outcome {
    color: var(--_muted);
    font-family: var(--_mono);
  }
  details.chip .ok {
    color: var(--_add);
  }
  details.chip .no {
    color: var(--_danger);
  }
  details.chip .lookup-part {
    padding: 0 12px 8px;
  }
  details.chip .lookup-part .eyebrow {
    margin: 4px 0;
  }
  details.chip pre,
  details.chip details.exact pre {
    margin: 0;
    font-size: var(--_xs);
    line-height: 1.5;
    font-family: var(--_mono);
    color: var(--_muted);
    white-space: pre-wrap;
    overflow-wrap: anywhere;
  }
  details.chip details.exact summary {
    font-size: var(--_xs);
    line-height: 1.4;
    color: var(--_muted);
    cursor: pointer;
    padding: 4px 0;
  }
`;
