// Record keys as changes show them: a composite key joins its parts with "," and escapes "\" and ","
// inside a part - ("a,b", "c") → "a\,b,c". Windows send the escaped key (?key=) and show the parts, never the raw string.

/** Parts → the key the server uses. */
export function recordKey(...parts: readonly string[]): string {
  return parts.map((p) => p.replace(/\\/g, '\\\\').replace(/,/g, '\\,')).join(',');
}

/** The key the server uses → its parts ("a\,b,c" → ["a,b", "c"]). A trailing lone "\" is kept as it is. */
export function recordKeyParts(key: string): string[] {
  const parts: string[] = [];
  let cur = '';
  for (let i = 0; i < key.length; i++) {
    const ch = key[i]!;
    if (ch === '\\' && i + 1 < key.length) cur += key[++i];
    else if (ch === ',') {
      parts.push(cur);
      cur = '';
    } else cur += ch;
  }
  parts.push(cur);
  return parts;
}
