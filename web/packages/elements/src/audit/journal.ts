// The mini audit log (design §2: "the same internal block" in the card's history, the record history and the audit
// window): who did what and when, in people's words, each entry with its number and a short fingerprint, marked intact,
// changed or unchecked after a verify. Entries are shown as written; nothing here decides anything, and nothing here hashes
// an entry: the chain is checked by the server (GET /audit/verify). A masked entry - sensitive values replaced for this
// viewer, its hash the stored one's - says "Hidden for you" instead of a fingerprint it could not stand behind.
import { css, html, nothing, type TemplateResult } from 'lit';
import { normalizeAuthor, type AuditEntry, type AuditVerifyResult } from '@vetoable/client';
import type { MessageKey } from '../messages.js';
import type { Words } from '../change/describe.js';
import { stageIcon, time, type Stage } from '../shared.js';
import { initials } from '../runs/steps.js';

/** Who acted, by name (actorName, actorAgent: ADR 0016 §18); the system as Vetoable. */
export function actorWords(w: Words, e: Pick<AuditEntry, 'actor' | 'actorName' | 'actorAgent'>): string {
  if (/^vetoable:/i.test(e.actor)) return w.t('actor.system');
  const via = e.actorAgent ?? normalizeAuthor(e.actor).via;
  const person = e.actorName && e.actorName !== e.actor ? e.actorName : normalizeAuthor(e.actor).person;
  return via ? w.t('actor.via', { person, agent: via }) : person;
}

export function eventWords(w: Words, event: string): string {
  const key = `event.${event}` as MessageKey;
  const s = w.t(key);
  return s === key ? event : s;
}

const QUESTION_EVENTS = new Set(['Asked', 'Answered']);

/** A run of one suggestion's Asked/Answered entries next to each other (two or more entries): one row in the Log. */
type Row = { kind: 'entry'; e: AuditEntry } | { kind: 'questions'; entries: AuditEntry[]; asked: number };

export function journalRows(entries: readonly AuditEntry[]): Row[] {
  const rows: Row[] = [];
  for (const e of entries) {
    const last = rows.at(-1);
    const isQ = QUESTION_EVENTS.has(e.event);
    if (isQ && last?.kind === 'questions' && last.entries[0]!.changeSetId === e.changeSetId) {
      last.entries.push(e);
      if (e.event === 'Asked') last.asked++;
    } else if (isQ && last?.kind === 'entry' && QUESTION_EVENTS.has(last.e.event) && last.e.changeSetId === e.changeSetId) {
      const pair = [last.e, e];
      rows[rows.length - 1] = { kind: 'questions', entries: pair, asked: pair.filter((x) => x.event === 'Asked').length };
    } else rows.push({ kind: 'entry', e });
  }
  return rows;
}

/**
 * open: show each entry's change with a button that opens it (the audit window lists many changes' entries).
 * groupQuestions (the Log tab, rehearsal 3): one suggestion's Asked/Answered entries next to each other are one row, "2
 * questions asked", which opens to show each of them. Every entry is still here and still checked - only folded; a group
 * with an entry the check did not pass is open and says so.
 */
export function journal(w: Words, entries: AuditEntry[], verified?: AuditVerifyResult | null, open?: (changeSetId: string) => void, groupQuestions = false): TemplateResult {
  const state = new Map<number, string>(verified?.entries.map((e) => [e.seq, e.state]) ?? []);
  // The whole log's check may name the changed entries only in its problems (QA pass 7 P13): they are marked too, and
  // what follows the first changed one cannot be vouched for.
  for (const p of verified?.problems ?? []) if (p.seq != null) state.set(p.seq, 'broken');
  const first = verified && !verified.intact ? verified.firstBroken : null;
  if (first != null) for (const e of entries) if (e.seq > first && !state.has(e.seq)) state.set(e.seq, 'unchecked');
  const entry = (e: AuditEntry, i: number) => {
      const s = state.get(e.seq);
      return html`<li part="journal-entry" tabindex=${i === 0 ? 0 : -1} data-state=${s ?? nothing} data-masked=${e.masked ? 'yes' : nothing}>
        ${eventIcon(e)}
        <span class="line">
          <span><span class="who">${actorWords(w, e)}</span> <span class="what">${e.sentence ?? eventWords(w, e.event)}</span>${e.package ? html` <span class="muted" part="package">· ${e.package}</span>` : nothing}</span>
          ${s ? html`<span class="state">${w.t(`journal.state.${s}` as MessageKey)}</span>` : nothing}
          <span class="seq"
            >${w.t('journal.seq', { seq: e.seq })} ·
            ${e.masked
              ? html`<span class="pill hidden" data-status="hidden" part="journal-hidden">${w.t('journal.hidden')}</span>`
              : html`<span title=${e.hash}>${w.t('journal.hash', { hash: e.hash.slice(-8) })}</span>`}</span
          >
          ${open
            ? html`<button type="button" class="linkish change" part="journal-change" aria-label=${w.t('audit.open')} @click=${() => open(e.changeSetId)}>
                ${w.t('audit.change.short', { id: e.changeSetId.slice(0, 8) })}
              </button>`
            : nothing}
        </span>
        ${time(e.at)}
      </li>`;
  };
  const rows: Row[] = groupQuestions ? journalRows(entries) : entries.map((e) => ({ kind: 'entry', e }));
  return html`<ol class="journal" part="journal" @keydown=${moveRows}>
    ${rows.map((r, i) => {
      if (r.kind === 'entry') return entry(r.e, i);
      const first = r.entries[0]!;
      const states = r.entries.map((e) => state.get(e.seq)).filter((s): s is string => !!s);
      const bad = states.find((s) => s !== 'ok');
      const shown = bad ?? (states.length === r.entries.length ? 'ok' : undefined);
      const seqs = `${r.entries[0]!.seq}–${r.entries.at(-1)!.seq}`;
      return html`<li part="journal-entry journal-group" tabindex=${i === 0 ? 0 : -1} data-state=${shown ?? nothing}>
        <span class="ic" aria-hidden="true">${initials(first.actorName || first.actor)}</span>
        <span class="line">
          <details class="group" ?open=${!!bad}>
            <summary><span class="what">${w.t(r.asked === 1 ? 'journal.questions.one' : 'journal.questions.many', { n: r.asked })}</span>
              <span class="seq">${w.t('journal.seqs', { seqs })}</span></summary>
            <ol class="journal inner">${r.entries.map((e) => entry(e, 1))}</ol>
          </details>
          ${shown ? html`<span class="state">${w.t(`journal.state.${shown}` as MessageKey)}</span>` : nothing}
          ${open
            ? html`<button type="button" class="linkish change" part="journal-change" aria-label=${w.t('audit.open')} @click=${() => open(first.changeSetId)}>
                ${w.t('audit.change.short', { id: first.changeSetId.slice(0, 8) })}
              </button>`
            : nothing}
        </span>
        ${time(r.entries.at(-1)!.at)}
      </li>`;
    })}
  </ol>`;
}

/** The icon of an entry (spec §4): the stage of proposed, applied and taken back; else ✦ for an assistant, or initials. */
function eventIcon(e: AuditEntry): TemplateResult {
  const stage: Stage | null = e.event === 'Proposed' ? 'propose' : e.event === 'Applied' ? 'apply' : e.event === 'Reverted' ? 'undo' : null;
  if (stage) return html`<span class="ic stage-ic" aria-hidden="true">${stageIcon(stage, 'head')}</span>`;
  if (e.actorAgent || /via agent:/i.test(e.actor)) return html`<span class="ic ai-ic" aria-hidden="true">✦</span>`;
  return html`<span class="ic" aria-hidden="true">${initials(e.actorName || e.actor)}</span>`;
}

/** J and K move between the entries (no writes here); never while typing, never with Ctrl/Alt/Cmd. */
function moveRows(e: KeyboardEvent): void {
  if (e.ctrlKey || e.altKey || e.metaKey) return;
  const key = e.key.toLowerCase();
  if (key !== 'j' && key !== 'k') return;
  const li = (e.composedPath()[0] as Element | null)?.closest?.('li[part~=journal-entry]') as HTMLElement | null;
  if (!li || e.composedPath()[0] !== li) return;
  // The rows a person sees, in order: a folded question group is its one row (J/K land on it, never on the entries
  // folded inside); an open one is its row, then its entries.
  const list = e.currentTarget as HTMLElement;
  const rows = ([...list.querySelectorAll('li[part~=journal-entry]')] as HTMLElement[]).filter((r) => !r.parentElement?.closest('details:not([open])'));
  const at = rows.indexOf(li);
  if (at < 0) return;
  const next = rows[Math.max(0, Math.min(rows.length - 1, at + (key === 'j' ? 1 : -1)))]!;
  e.preventDefault();
  li.tabIndex = -1;
  next.tabIndex = 0;
  next.focus();
}

/** The verify result in one sentence, then each problem by its code (the server's text when the code is new). */
export function verifyLine(w: Words, r: AuditVerifyResult): TemplateResult {
  const head = r.intact
    ? w.t(r.checked === 1 ? 'verify.intact.one' : 'verify.intact.many', { n: r.checked })
    : r.firstBroken === null
      ? w.t('verify.differs') // no entry was changed: entries are missing, or a stored suggestion is not what its entries say
      : w.t('verify.broken', { seq: r.firstBroken });
  return html`<div class="verify" part="verify" role="status" data-intact=${r.intact ? 'yes' : 'no'}>
    <p>${head}</p>
    ${r.problems.length > 0
      ? html`<ul>
          ${r.problems.map((p) => {
            const key = `verify.problem.${p.code}` as MessageKey;
            const text = w.t(key, { seq: p.seq ?? '?' });
            return html`<li>${text === key ? p.text : text}</li>`;
          })}
        </ul>`
      : nothing}
  </div>`;
}

export const journalStyles = css`
  /* One suggestion's questions, folded (rehearsal 3): a quiet summary; open, its entries as they are, indented. */
  .journal .group > summary {
    cursor: pointer;
    list-style-position: inside;
  }
  .journal .group > summary .seq {
    margin-left: 6px;
  }
  .journal .journal.inner {
    margin-top: 6px;
  }
  .journal {
    list-style: none;
    margin: 0;
    padding: 0;
  }
  .journal li {
    display: grid;
    grid-template-columns: 22px minmax(0, 1fr) auto;
    gap: 12px;
    align-items: start;
    padding: 8px 12px;
    border-radius: var(--_radius-code);
    font-size: var(--_sm);
  }
  .journal li:hover {
    background: var(--_soft);
  }
  .journal li:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: -2px;
  }
  .journal .ic {
    width: 22px;
    height: 22px;
    border-radius: var(--_radius-code);
    display: grid;
    place-items: center;
    background: var(--_soft);
    color: var(--_muted);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
  }
  .journal .ic.ai-ic {
    background: var(--_voice-bg);
    color: var(--_ai);
  }
  .journal .ic.stage-ic {
    background: none;
    color: var(--_accent);
  }
  .journal .line {
    display: flex;
    flex-wrap: wrap;
    gap: 2px 8px;
    align-items: baseline;
    min-width: 0;
  }
  .journal .who {
    font-weight: 600;
  }
  .journal .what {
    color: var(--_muted);
  }
  .journal .seq {
    flex-basis: 100%;
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    color: var(--_muted);
  }
  .journal .hidden {
    padding: 2px 6px;
  }
  .journal li[data-state='broken'] {
    box-shadow: inset 3px 0 0 var(--_danger);
    background: color-mix(in srgb, var(--_danger) 6%, transparent);
  }
  .journal li[data-state='broken'] .state {
    color: var(--_danger);
    font-weight: 600;
  }
  .journal li[data-state='unchecked'] .state {
    color: var(--_warn);
    font-weight: 600;
  }
  .journal li[data-state='ok'] .state {
    color: var(--_add);
  }
  .verify {
    margin: 8px 0 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    border: 1px solid var(--_line);
    font-size: var(--_sm);
  }
  .verify[data-intact='yes'] {
    border-color: var(--_add);
    color: var(--_add);
  }
  .verify[data-intact='no'] {
    border-color: var(--_danger);
    color: var(--_danger);
  }
  .verify p {
    margin: 0;
    font-weight: 600;
  }
  .verify ul {
    margin: 4px 0 0;
    padding-left: 22px;
  }
  @container (max-width: 520px) {
    .journal li {
      grid-template-columns: 22px minmax(0, 1fr);
    }
    .journal li > .time {
      grid-column: 2;
    }
  }
`;
