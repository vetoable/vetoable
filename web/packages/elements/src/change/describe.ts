// A change in people's words (review E4-3). The server's words come first (title, summary, actionLabel, field labels and
// types, effect text, all in the spec); without them (an older server) the window composes the most telling line
// it can from the diff, so two similar changes never look the same in a list. Values are formatted by the field's type in
// the reader's language: money with the field's currency or the host's (currency="EUR" on the element or any ancestor),
// numbers, dates, yes/no. A value of unknown type is shown as it came.
import { html, nothing, type TemplateResult } from 'lit';
import { recordKeyParts, type Change, type FieldChange, type RecordChange } from '@vetoable/client';
import type { MessageKey, Params } from '../messages.js';

export interface Words {
  t: (key: MessageKey, params?: Params) => string;
  locale: string;
  /** The host's currency for money fields that do not carry one; null: a plain amount. */
  currency: string | null;
}

const isNumeric = (v: string) => v.trim() !== '' && !Number.isNaN(Number(v));

/** One value of a field, for people. null is "no value". */
export function formatValue(w: Words, f: Pick<FieldChange, 'type' | 'currency'>, v: string | null): string {
  if (v === null) return w.t('diff.none');
  try {
    switch (f.type) {
      case 'money': {
        if (!isNumeric(v)) return v;
        const currency = f.currency ?? w.currency;
        return currency
          ? new Intl.NumberFormat(w.locale, { style: 'currency', currency }).format(Number(v))
          : new Intl.NumberFormat(w.locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(Number(v));
      }
      case 'number':
        return isNumeric(v) ? new Intl.NumberFormat(w.locale).format(Number(v)) : v;
      case 'date':
        if (/^\d{4}-\d{2}-\d{2}$/.test(v)) {
          const d = new Date(`${v}T00:00:00`);
          return Number.isNaN(d.getTime()) ? v : new Intl.DateTimeFormat(w.locale, { dateStyle: 'medium' }).format(d);
        }
        return formatInstant(v) ?? v;
      case 'datetime':
        return formatInstant(v) ?? v; // exactly as the decisions' times (formatWhen): the viewer's zone and format
      case 'boolean':
        return /^(true|1|yes)$/i.test(v) ? w.t('value.yes') : /^(false|0|no)$/i.test(v) ? w.t('value.no') : v;
      default:
        // A point in time the server could not type (an event log's CreationTime, say): the viewer's time all the same,
        // never "2026-12-15T02:27:55.7265480Z" beside decisions written in local time.
        return INSTANT.test(v) ? (formatInstant(v) ?? v) : v;
    }
  } catch {
    return v; // an unknown currency code, say: the value as it came beats an error
  }
}

/** An ISO 8601 date and time with its zone (Z or ±hh:mm): an instant, the same for every viewer. */
const INSTANT = /^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})$/i;

const instantFormats = new Map<string, Intl.DateTimeFormat>();

/**
 * A date and time in the viewer's zone, in the format the decisions use ("Dec 14, 2026, 9:29 PM": medium date, short
 * time). .NET writes seven fraction digits; they are cut to three, which every browser parses. null: not a date.
 */
export function formatInstant(v: string, locale?: string): string | null {
  const d = new Date(v.replace(/(\.\d{3})\d+/, '$1').replace(' ', 'T'));
  if (Number.isNaN(d.getTime())) return null;
  const key = locale ?? '';
  let f = instantFormats.get(key);
  if (!f) instantFormats.set(key, (f = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' })));
  return f.format(d);
}

export function fieldLabel(f: FieldChange): string {
  return f.label ?? f.field;
}

/** "Order 10249"; a composite key's parts are shown apart, never the escaped string. */
/** An entity in people's words: the server's label ("Order line"), else its code name split into words. */
export function entityWords(entity: string, label?: string | null): string {
  return label || entity.replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/^./, (c) => c.toUpperCase());
}

/** "Order line 4", "Refund (new)": the record by its entity's label (entityLabel, ADR 0016 §18), never the code name. */
export function recordName(w: Words, r: Pick<RecordChange, 'entity' | 'key' | 'kind'> & { entityLabel?: string | null }, parts: (key: string) => string[]): string {
  const entity = entityWords(r.entity, r.entityLabel);
  if (r.kind === 'added') return w.t('diff.record.added', { entity });
  const key = parts(r.key).join(' · ');
  return w.t(r.kind === 'deleted' ? 'diff.record.deleted' : 'diff.record.modified', { entity, key });
}

/** The amount the change is about: the first money field of a new row, else of any row (its value after). */
export function mainAmount(w: Words, c: Change): string | null {
  const money = (rs: RecordChange[]) => rs.flatMap((r) => r.fields).find((f) => f.type === 'money' && f.after !== null);
  const f = money(c.records.filter((r) => r.kind === 'added')) ?? money(c.records);
  return f ? formatValue(w, f, f.after) : null;
}

/** The record the change is about: the first existing row it touches. */
function mainRecord(w: Words, c: Change, parts: (key: string) => string[]): string | null {
  const r = c.records.find((x) => x.kind !== 'added') ?? c.records[0];
  return r ? recordName(w, r, parts) : null;
}

export function actionName(c: Change): string {
  return c.actionLabel ?? c.action;
}

/** The server's title; else "Refund $86.40 · Order 10249" from what the change carries. */
export function titleOf(w: Words, c: Change, parts: (key: string) => string[]): string {
  if (c.title) return c.title;
  const amount = mainAmount(w, c);
  const what = amount ? `${actionName(c)} ${amount}` : actionName(c);
  const record = mainRecord(w, c, parts);
  return record ? `${what} · ${record}` : what;
}

/**
 * What tells this change from a similar one: the server's summary; else the first short text a new
 * row gets, and - when the title could not name an amount - the first value of the diff.
 */
export function summaryOf(_w: Words, c: Change): string | null {
  // Only the server's people-ready line (the reason argument, masked). Lists carry none (ADR 0016 §14), and then the row
  // shows none: never a value picked from the diff, which can be anything - a timestamp of a row the app also inserted.
  return c.summary ?? null;
}


/** How much of a reason a list row or a compact card shows (about the server's old cut). */
export const SHORT_REASON = 120;

/**
 * A reason, short (rehearsal 3: "…brings stock from 100 to 150, under…" was cut mid-sentence): whole when it fits; else up to
 * the last sentence end within the limit, else the last word boundary, then an ellipsis. Never mid-word.
 */
export function shortReason(text: string, limit = SHORT_REASON): string {
  const t = text.trim();
  if (t.length <= limit) return t;
  const head = t.slice(0, limit);
  let end = -1;
  for (const m of head.matchAll(/[.!?](?=\s)/g)) end = m.index! + 1;
  if (end >= Math.floor(limit / 3)) return `${head.slice(0, end)} …`;
  const space = head.search(/\s\S*$/);
  const cut = (space > 0 ? head.slice(0, space) : head).replace(/[\s,;:–—-]+$/, '');
  return `${cut}…`;
}

/** The reason in a row or a compact card: shortened to see, whole as its title and to a screen reader. */
export function reasonLine(text: string, cls: string, part?: string): TemplateResult {
  const short = shortReason(text);
  if (short === text.trim()) return html`<span class=${cls} part=${part ?? nothing}>${text}</span>`;
  return html`<span class=${cls} part=${part ?? nothing} title=${text}><span aria-hidden="true">${short}</span><span class="vh">${text}</span></span>`;
}

/** The title with its key quiet - "Restock · Adventurer GPS Watch" and a small grey "#99" (product map §3): two records may share a name. */
export function quietTitle(w: Words, c: Change): TemplateResult {
  const full = titleOf(w, c, recordKeyParts);
  const m = /^(.*?\S)\s*·?\s*(#[^\s·]+)$/.exec(full);
  if (!m) return html`${full}`;
  // The key glued to the title's last word: "#99" never wraps to a line of its own.
  const at = m[1]!.lastIndexOf(' ');
  const head = at < 0 ? '' : m[1]!.slice(0, at + 1);
  const last = at < 0 ? m[1]! : m[1]!.slice(at + 1);
  return html`${head}<span class="glue">${last}&nbsp;<span class="key" part="key">${m[2]}</span></span>`;
}
