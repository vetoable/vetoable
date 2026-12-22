// Display helpers. Money is US dollars; times are the visitor's local time.
const money = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });
const time = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit' });

export function formatMoney(n: number): string {
  return money.format(n);
}

export function formatTime(iso: string): string {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '' : time.format(d);
}

/** Display value of a diff cell. Null means "no value" (new or removed record). */
export function formatValue(v: string | number | null, kind: 'money' | 'text' | 'status' | 'masked'): string {
  if (v === null) return '—';
  if (kind === 'masked') return '***';
  if (kind === 'money' && typeof v === 'number') return formatMoney(v);
  if (kind === 'money' && typeof v === 'string' && v.trim() !== '' && !Number.isNaN(Number(v))) return formatMoney(Number(v));
  return String(v);
}

/** Status words on screen; an unknown word is shown as it came. */
export function statusLabel(s: string): string {
  return (STATUS_LABEL as Record<string, string>)[s] ?? s.replace(/-/g, ' ');
}
export const STATUS_LABEL = {
  proposed: 'proposed',
  waiting: 'waiting',
  approved: 'approved',
  applied: 'applied',
  stale: 'stale',
  rejected: 'rejected',
  withdrawn: 'withdrawn',
  'taken-back': 'taken back',
  expired: 'expired',
  failed: 'failed',
} as const;

/** Whole amounts without cents ("$5,000"), others as usual. */
export function formatMoneyShort(n: number): string {
  return Number.isInteger(n) ? formatMoney(n).replace(/\.00$/, '') : formatMoney(n);
}
