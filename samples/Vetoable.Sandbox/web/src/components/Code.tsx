// The code panel: fragments cut from the real sources at the server's build
// (GET /sandbox/snippets), with a tiny highlighter (keywords, strings, comments).
import { useEffect, useState, type ReactNode } from 'react';
import type { SandboxApi, Snippet } from '../api/types';
import { GITHUB_URL } from '../copy';
import { useSandboxCtx } from '../state/context';

export type SnippetName = 'setup' | 'code' | 'rules' | 'masking' | 'policy';

const cache = new WeakMap<SandboxApi, Promise<Snippet[]>>();
export function useSnippets(): Snippet[] | null {
  const { api } = useSandboxCtx();
  const [list, setList] = useState<Snippet[] | null>(null);
  useEffect(() => {
    let p = cache.get(api);
    if (!p) {
      p = api.snippets();
      cache.set(api, p);
      p.catch(() => cache.delete(api));
    }
    let live = true;
    p.then((s) => live && setList(s), () => live && setList([]));
    return () => {
      live = false;
    };
  }, [api]);
  return list;
}

const TOKEN = /(\/\/.*$)|("(?:[^"\\]|\\.)*")|(\b(?:public|private|static|readonly|sealed|class|async|await|var|new|if|return|throw|void|decimal|int|string|Task|true|false)\b)/g;

function highlight(line: string): ReactNode[] {
  const out: ReactNode[] = [];
  let last = 0;
  for (const m of line.matchAll(TOKEN)) {
    const i = m.index ?? 0;
    if (i > last) out.push(line.slice(last, i));
    out.push(
      <span key={i} className={m[1] ? 'c' : m[2] ? 's' : 'k'}>
        {m[0]}
      </span>,
    );
    last = i + m[0].length;
  }
  if (last < line.length) out.push(line.slice(last));
  return out;
}

/** One fragment; `mark` highlights a line by the server's key; `around` shows only that many lines around it. */
export function CodeBlock({ name, mark, range, around }: { name: SnippetName; mark?: string; range?: [number, number]; around?: number }) {
  const list = useSnippets();
  const s = list?.find((x) => x.name === name);
  if (!list) return <div className="skeleton code-skeleton" aria-busy="true" />;
  if (!s) return null;
  const lines = s.code.split('\n');
  const hl = mark ? s.highlights[mark] : undefined;
  const [from, to] =
    range ?? (around !== undefined && hl ? [Math.max(1, hl - around), Math.min(lines.length, hl + around)] : [1, lines.length]);
  const [file, ...rest] = s.title.split(' — ');
  return (
    <figure className="code" data-snippet={s.name}>
      <figcaption>
        <span className="code-file">{file}</span> {rest.length > 0 && <span className="code-cap">{rest.join(' — ')}</span>}
      </figcaption>
      <pre tabIndex={0} aria-label={`${file} source, lines ${s.startLine + from - 1} to ${s.startLine + to - 1}`}>
        <code>
          {lines.slice(from - 1, to).map((l, i) => {
            const n = from + i;
            return (
              <span key={n} className={n === hl ? 'ln hl' : 'ln'} data-line={s.startLine + n - 1}>
                {highlight(l)}
                {'\n'}
              </span>
            );
          })}
        </code>
      </pre>
    </figure>
  );
}

/** Tabs over all fragments (back office "Code"). */
export function CodePanel({ initial = 'setup', mark }: { initial?: SnippetName; mark?: Partial<Record<SnippetName, string>> }) {
  const list = useSnippets();
  const [tab, setTab] = useState<SnippetName>(initial);
  const [copied, setCopied] = useState(false);
  return (
    <div className="codepanel">
      <div className="tabs" role="tablist" aria-label="Files">
        {(list ?? []).map((s, _i, all) => {
          const file = s.title.split(' — ')[0]!;
          const shared = all.filter((x) => x.title.split(' — ')[0] === file).length > 1;
          return (
            <button key={s.name} role="tab" type="button" aria-selected={tab === s.name} className="tab" onClick={() => setTab(s.name as SnippetName)}>
              {shared ? `${file} · ${s.name}` : file}
            </button>
          );
        })}
      </div>
      <div role="tabpanel">
        <CodeBlock name={tab} mark={mark?.[tab]} />
      </div>
      <p className="code-foot">
        <a href={GITHUB_URL} target="_blank" rel="noreferrer">
          View on GitHub ↗
        </a>
        <code className="install">dotnet add package Vetoable</code>
        <button
          type="button"
          className="btn small"
          onClick={() => {
            void navigator.clipboard?.writeText('dotnet add package Vetoable').then(() => setCopied(true), () => {});
          }}
        >
          {copied ? 'Copied' : 'Copy'}
        </button>
      </p>
    </div>
  );
}
