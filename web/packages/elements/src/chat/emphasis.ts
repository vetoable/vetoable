// The AI's chat text, read as people expect (rehearsal 3: "**Restock:**" showed its stars). Common markdown emphasis is
// drawn, never interpreted: **bold** and __bold__ as <strong>, *italic* and _italic_ as <em>, a line starting "- ", "* " or
// "+ " as a bullet "•", "# heading" without its marks. Everything else stays the text it is: a link, an image, HTML or a
// code fence is shown as written - nothing here makes an element that acts or loads (the same rule as answers, ADR 0023 §5).
// Only Lit text bindings and the two inline tags are used: no innerHTML, no unsafeHTML.
import { html, type TemplateResult } from 'lit';

/** **bold** / __bold__, then *italic* / _italic_: delimiters that hug their words (not "2 * 3"), on one line. */
const EMPHASIS = /(\*\*|__)(?=\S)([^\n]*?\S)\1|(?<![\w*])\*(?=[^\s*])([^*\n]*?[^\s*])\*(?![\w*])|(?<![\w_])_(?=[^\s_])([^_\n]*?[^\s_])_(?![\w_])/g;

function inline(line: string): (string | TemplateResult)[] {
  const out: (string | TemplateResult)[] = [];
  let at = 0;
  for (const m of line.matchAll(EMPHASIS)) {
    if (m.index! > at) out.push(line.slice(at, m.index));
    out.push(m[2] !== undefined ? html`<strong>${m[2]}</strong>` : html`<em>${m[3] ?? m[4]}</em>`);
    at = m.index! + m[0].length;
  }
  if (at < line.length) out.push(line.slice(at));
  return out;
}

/** The text with its emphasis drawn: line by line, bullets as "• ", headings without "#", the rest as it came. */
export function emphasis(text: string): (string | TemplateResult)[] {
  const lines = text.split('\n');
  const out: (string | TemplateResult)[] = [];
  lines.forEach((raw, i) => {
    let line = raw;
    const bullet = /^(\s*)[-*+]\s+(?=\S)/.exec(line);
    if (bullet) line = `${bullet[1]}• ${line.slice(bullet[0].length)}`;
    else line = line.replace(/^(\s*)#{1,6}\s+(?=\S)/, '$1');
    out.push(...inline(line));
    if (i < lines.length - 1) out.push('\n');
  });
  return out;
}
