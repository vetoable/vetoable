// Reading tolerant JSON: camelCase or PascalCase, ids as numbers or strings; raw tool output stays byte-exact.


export type Obj = Record<string, unknown>;

export function isObj(v: unknown): v is Obj {
  return typeof v === 'object' && v !== null && !Array.isArray(v);
}

/** Read the first present key, trying camelCase and PascalCase of each name. */
export function get(o: unknown, ...names: string[]): unknown {
  if (!isObj(o)) return undefined;
  for (const n of names) {
    if (n in o) return o[n];
    const pascal = n.charAt(0).toUpperCase() + n.slice(1);
    if (pascal in o) return o[pascal];
  }
  return undefined;
}

export const str = (v: unknown, d = ''): string => (typeof v === 'string' ? v : typeof v === 'number' ? String(v) : d);
export const strOrNull = (v: unknown): string | null => (v == null || v === '' ? null : str(v));
export const num = (v: unknown, d = 0): number => {
  if (typeof v === 'number') return v;
  if (typeof v === 'string' && v.trim() !== '' && !Number.isNaN(Number(v))) return Number(v);
  return d;
};
export const numOrNull = (v: unknown): number | null => {
  if (v == null || v === '') return null;
  const n = num(v, NaN);
  return Number.isNaN(n) ? null : n;
};
export const arr = (v: unknown): unknown[] => (Array.isArray(v) ? v : []);
export const bool = (v: unknown): boolean => v === true || v === 'true';
/** Raw tool output must stay byte-exact: a string stays as is; anything else is shown as JSON. */
export const rawText = (v: unknown): string => (typeof v === 'string' ? v : v == null ? '' : JSON.stringify(v));
