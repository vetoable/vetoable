// A tool's answer as people read it (sandbox QA pass 6-7, P12): what the assistant got back is shown, not retold. JSON is
// laid out one value per line, its strings shown as their text - real line breaks and quotes, no \n or \" escapes - and
// members whose value is null left out (nothing to read there). Every value shown is the one sent, numbers as written;
// only the layout changes. Text that is not JSON is shown as it came. The exact bytes stay one fold below (rawBlock).
import { html, nothing, type TemplateResult } from 'lit';
import type { Words } from './change/describe.js';

/** A JSON value with its literals as written: a number keeps "612.30". */
type Node = { kind: 'string'; text: string } | { kind: 'literal'; text: string } | { kind: 'array'; items: Node[] } | { kind: 'object'; members: [string, Node][] };

/** The answer laid out for reading; the text as it came when it is not JSON. */
export function readable(text: string | null): string {
  if (text === null) return '';
  try {
    JSON.parse(text);
  } catch {
    return text;
  }
  const node = parse(text);
  return node.kind === 'string' ? node.text : layout(node, '');
}

/** Valid JSON (checked first) into nodes, keeping each literal's own characters. */
function parse(text: string): Node {
  let i = 0;
  const ws = () => {
    while (/\s/.test(text[i] ?? '')) i++;
  };
  const value = (): Node => {
    ws();
    const ch = text[i];
    if (ch === '"') {
      let j = i + 1;
      while (text[j] !== '"') j += text[j] === '\\' ? 2 : 1;
      const s = JSON.parse(text.slice(i, j + 1)) as string;
      i = j + 1;
      return { kind: 'string', text: s };
    }
    if (ch === '[') {
      i++;
      const items: Node[] = [];
      ws();
      if (text[i] === ']') return i++, { kind: 'array', items };
      for (;;) {
        items.push(value());
        ws();
        if (text[i++] === ']') return { kind: 'array', items };
      }
    }
    if (ch === '{') {
      i++;
      const members: [string, Node][] = [];
      ws();
      if (text[i] === '}') return i++, { kind: 'object', members };
      for (;;) {
        const key = value() as { kind: 'string'; text: string };
        ws();
        i++; // ':'
        members.push([key.text, value()]);
        ws();
        if (text[i++] === '}') return { kind: 'object', members };
      }
    }
    const start = i;
    while (i < text.length && !/[\s,\]}]/.test(text[i]!)) i++;
    return { kind: 'literal', text: text.slice(start, i) };
  };
  return value();
}

function layout(n: Node, indent: string): string {
  if (n.kind === 'string') return `"${n.text}"`;
  if (n.kind === 'literal') return n.text;
  const inner = `${indent}  `;
  if (n.kind === 'array') return n.items.length === 0 ? '[]' : `[\n${n.items.map((x) => inner + layout(x, inner)).join(',\n')}\n${indent}]`;
  const shown = n.members.filter(([, v]) => !(v.kind === 'literal' && v.text === 'null'));
  return shown.length === 0 ? '{}' : `{\n${shown.map(([k, v]) => `${inner}"${k}": ${layout(v, inner)}`).join(',\n')}\n${indent}}`;
}

/** The readable answer, and - when the layout changed anything - the exact bytes in a fold of their own. */
export function rawBlock(w: Words, text: string | null): TemplateResult {
  const raw = text ?? '';
  const shown = readable(text);
  return html`<pre class="code" part="raw">${shown}</pre>
    ${shown === raw
      ? nothing
      : html`<details class="exact">
          <summary>${w.t('raw.exact')}</summary>
          <pre class="code raw" part="raw-exact">${raw}</pre>
        </details>`}`;
}
