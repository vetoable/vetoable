// Review E4-2, the sandbox's scan carried over (retro §9-10): the runtime guard is the lock, this scan proves nobody
// walks around it in the windows' code.
//  1. Only base.ts (and <vetoable-root> in it) touches the raw client; index.ts may re-export the class for hosts.
//  2. Every write on the client is called inside a withGesture(...) call, and every method that calls withGesture is run
//     only from a click or keydown handler in a template (or from another such method) - never a submit: the browser
//     marks a script's form.requestSubmit() trusted.
//  3. No window reaches the transport or a cache writer.
// The list of writes is not typed by hand: it is every member of VetoableClient outside READS.
import { describe, expect, it } from 'vitest';
import { READS, VetoableClient } from '@vetoable/client';

const SOURCES = import.meta.glob('../src/**/*.ts', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
const files = Object.keys(SOURCES);
const strip = (s: string) => s.replace(/\/\*[\s\S]*?\*\//g, (m) => m.replace(/[^\n]/g, ' ')).replace(/\/\/[^\n]*/g, (m) => ' '.repeat(m.length));

const WRITES = Object.getOwnPropertyNames(VetoableClient.prototype).filter((n) => n !== 'constructor' && !(READS as readonly string[]).includes(n));
const WRITE_CALL = new RegExp(`\\bapi\\.(${WRITES.join('|')})\\(`, 'g');
const METHOD_DEF = /^\s*(?:(?:private|protected|public|static|override|async)\s+)*(\w+)\s*\([^)]*\)\s*(?::\s*[^{]+)?\{\s*$/;
const HANDLER = /@(click|keydown)=/;

/** The method whose body holds position i. */
function enclosingMethod(text: string, i: number): string {
  for (const line of text.slice(0, i).split('\n').reverse()) {
    const m = METHOD_DEF.exec(line);
    if (m && !['if', 'for', 'while', 'switch', 'catch'].includes(m[1]!)) return m[1]!;
  }
  return '?';
}

/** Whether position i is inside the parentheses of a withGesture( call within the same method. */
function insideGesture(text: string, i: number): boolean {
  const before = text.slice(0, i);
  const at = before.lastIndexOf('withGesture(');
  if (at < 0 || enclosingMethod(text, at) !== enclosingMethod(text, i)) return false;
  let depth = 0;
  for (const ch of before.slice(at + 'withGesture'.length)) depth += ch === '(' ? 1 : ch === ')' ? -1 : 0;
  return depth > 0;
}

/** Methods that call withGesture, and whether each is run only from template handlers (or from another such method). */
function gestureMethods(text: string): { name: string; ok: boolean; sites: string[] }[] {
  const names = new Set([...text.matchAll(/withGesture\(/g)].map((m) => enclosingMethod(text, m.index!)));
  const ok = new Set<string>();
  const sites = (name: string) => [...text.matchAll(new RegExp(`this\\.${name}\\(`, 'g'))].map((m) => ({ i: m.index!, line: text.slice(text.lastIndexOf('\n', m.index!) + 1, text.indexOf('\n', m.index!)) }));
  // Fixpoint over wrappers: a method is fine when every call of it sits in a handler line or in a method already fine.
  const all = new Set(names);
  for (const n of [...names]) for (const s of sites(n)) all.add(enclosingMethod(text, s.i));
  let changed = true;
  while (changed) {
    changed = false;
    for (const n of all) {
      if (ok.has(n)) continue;
      const ss = sites(n);
      if (ss.length > 0 && ss.every((s) => HANDLER.test(s.line) || ok.has(enclosingMethod(text, s.i)))) {
        ok.add(n);
        changed = true;
      }
    }
  }
  return [...names].map((name) => ({ name, ok: ok.has(name), sites: sites(name).map((s) => s.line.trim()) }));
}

function writesOutsideGesture(text: string): string[] {
  return [...text.matchAll(WRITE_CALL)].filter((m) => !insideGesture(text, m.index!)).map((m) => `${m[0]} in ${enclosingMethod(text, m.index!)}`);
}

describe('scan of the windows (review E4-2)', () => {
  it('sees the windows, not nothing, and would catch each kind of mistake', () => {
    expect(files.length).toBeGreaterThanOrEqual(8);
    expect(WRITES).toEqual(expect.arrayContaining(['approve', 'reject', 'withdraw', 'apply', 'revert', 'propose']));
    const calls = files.flatMap((f) => [...strip(SOURCES[f]!).matchAll(WRITE_CALL)]);
    expect(calls.length).toBeGreaterThanOrEqual(5);

    const inLifecycle = `
  override connectedCallback(): void {
    void this.api.approve(this.id, 1);
  }`;
    expect(writesOutsideGesture(inLifecycle)).toEqual(['api.approve( in connectedCallback']);

    const afterGesture = `
  private act(e: Event): void {
    withGesture(e, () => undefined);
    void this.api.approve(this.id, 1);
  }`;
    expect(writesOutsideGesture(afterGesture)).toHaveLength(1);

    const gestureFromEffect = `
  protected override updated(): void {
    this.act(new Event('click'));
  }
  private act(e: Event): void {
    withGesture(e, () => this.api.approve(this.id, 1));
  }
  render() { return html\`<button @click=\${(e: Event) => this.act(e)}>\`; }`;
    expect(gestureMethods(gestureFromEffect)).toEqual([{ name: 'act', ok: false, sites: expect.any(Array) }]);

    const fine = `
  private act(e: Event): void {
    withGesture(e, () => this.api.approve(this.id, 1));
  }
  render() { return html\`<button @click=\${(e: Event) => this.act(e)}>\`; }`;
    expect(gestureMethods(fine)).toEqual([{ name: 'act', ok: true, sites: expect.any(Array) }]);
    expect(writesOutsideGesture(fine)).toEqual([]);
  });

  it('only base.ts touches the raw client (index.ts re-exports the class for hosts)', () => {
    const bad: string[] = [];
    for (const f of files) {
      if (f.endsWith('/base.ts')) continue;
      const text = strip(SOURCES[f]!);
      for (const m of text.matchAll(/\b(getClient|guardWrites|resolveClient|VetoableClient)\b|\.client\b/g)) {
        const line = text.slice(text.lastIndexOf('\n', m.index!) + 1, text.indexOf('\n', m.index!));
        if (f.endsWith('/index.ts') && m[0] === 'VetoableClient' && /^export \{/.test(line.trim())) continue;
        bad.push(`${f}: ${line.trim()}`);
      }
    }
    expect(bad).toEqual([]);
  });

  it('every write is inside withGesture, and every gesture comes from a click or key handler (never a submit)', () => {
    const bad: string[] = [];
    for (const f of files) {
      const text = strip(SOURCES[f]!);
      for (const w of writesOutsideGesture(text)) bad.push(`${f}: ${w}`);
      for (const g of gestureMethods(text)) if (!g.ok) bad.push(`${f}: ${g.name} is run from ${g.sites.join(' | ') || 'nowhere'}`);
    }
    expect(bad).toEqual([]);
  });

  /** Tags that name an action and carry a click and a key handler, or a key handler on a button. */
  function doubleHandlers(text: string): string[] {
    const bad: string[] = [];
    for (const m of text.matchAll(/<(\w[\w-]*)\b((?:[^>"'`]|"[^"]*"|'[^']*'|`[^`]*`|\$\{[^}]*\})*)>/g)) {
      const [, tag, attrs] = m as unknown as [string, string, string];
      const click = /@click=/.test(attrs);
      const key = /@keydown=/.test(attrs);
      if (/data-action=/.test(attrs) && click && key) bad.push(`<${tag}> with data-action has both @click and @keydown`);
      if (tag === 'button' && key) bad.push('<button> with @keydown');
    }
    return bad;
  }

  it('one press is one write: no data-action element has both @click and @keydown, and no button has @keydown', () => {
    expect(doubleHandlers('<button data-action="approve" @click=${a} @keydown=${b}>')).toHaveLength(2);
    expect(doubleHandlers('<button\n  data-action="x"\n  @keydown=${(e) => go(e)}\n>')).toEqual(['<button> with @keydown']);
    expect(doubleHandlers('<textarea data-action="sendChatMessage" @keydown=${k}></textarea><button data-action="sendChatMessage" @click=${c}>')).toEqual([]);
    const bad = files.flatMap((f) => doubleHandlers(strip(SOURCES[f]!)).map((x) => `${f}: ${x}`));
    expect(bad).toEqual([]);
  });

  it('no window reaches the transport or writes the cache', () => {
    const bad = files.filter((f) => /\.transport\b|changes\.(put|forget|subscribe)\b|\bdoFetch\b/.test(strip(SOURCES[f]!)));
    expect(bad).toEqual([]);
  });
});
