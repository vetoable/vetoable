// The card's pieces as pure templates: the status pill, the business diff with before/after and "now", planned effects,
// approvals and decisions. Carried over from the sandbox's ChangeCard (markup and rules), rewritten as Lit templates.
// They take words and data only; no rights are decided here (U1).
import { html, nothing, type TemplateResult } from 'lit';
import { recordKeyParts, type Change, type RecordChange, type StatusWord } from '@vetoable/client';
import type { MessageKey, Params } from '../messages.js';
import { entityWords, fieldLabel, formatInstant, formatValue, recordName, type Words } from './describe.js';
import { stageIcon, stageOf } from '../shared.js';

export type T = (key: MessageKey, params?: Params) => string;

/** "waiting" plus the computed words: out of date when the data moved. */
export function shownStatus(c: Pick<Change, 'status' | 'outOfDate'>): StatusWord {
  return c.outOfDate ? 'out-of-date' : c.status;
}

export function statusLabel(t: T, status: StatusWord): string {
  const key = `status.${status}` as MessageKey;
  const label = t(key);
  return label === key ? status.replace(/-/g, ' ') : label;
}

/** The status in the one vocabulary (product map §3): "Waiting for you" when it waits for this person, else for others. */
export function statusText(t: T, c: Pick<Change, 'status' | 'outOfDate'> & { can?: Pick<Change['can'], 'approve'> }): string {
  const s = shownStatus(c);
  return s === 'waiting' && c.can?.approve ? t('status.waiting.you') : statusLabel(t, s);
}

export function statusPill(t: T, c: Pick<Change, 'status' | 'outOfDate' | 'approvals' | 'requiredApprovals'> & { can?: Pick<Change['can'], 'approve'> }): TemplateResult {
  const s = shownStatus(c);
  const text = statusText(t, c);
  const stage = stageOf(s);
  return html`<span class="pill" part="status" data-status=${s}>${stage ? stageIcon(stage, 'pill') : nothing}${text}</span>`;
}

/** Applied (or taken back) changed the data; open will; anything else did not. */
export function diffHeading(t: T, status: StatusWord): string {
  if (status === 'applied' || status === 'taken-back') return t('diff.did');
  if (status === 'waiting' || status === 'proposed' || status === 'approved') return t('diff.will');
  return t('diff.would');
}

export function isOpen(status: StatusWord): boolean {
  return status === 'waiting' || status === 'proposed' || status === 'approved';
}

const LONG = 28;

/** "the new refund": the referenced entity by its label in this change (else its name in words), lower case in a sentence. */
function refWords(records: RecordChange[], entity: string): string {
  return entityWords(entity, records.find((r) => r.entity === entity)?.entityLabel).toLowerCase();
}

/**
 * A value as the cell shows it. A field this person may not read comes as *** with type masked (ADR 0016 §15): shown in
 * the hidden style, and said as "hidden for you" to a screen reader rather than read out as stars.
 */
function shown(w: Words, f: RecordChange['fields'][number], v: string | null): TemplateResult | string {
  const text = formatValue(w, f, v);
  if (f.type !== 'masked' || v === null) return text;
  return html`<span class="hidden" part="masked" title=${w.t('diff.masked')}><span aria-hidden="true">${text}</span><span class="vh">${w.t('diff.masked')}</span></span>`;
}

/**
 * The rows of an event log or outbox (ADR 0019/0021: the tables hidden from agents): on a person's card only their one
 * line, "Will notify: ProductPriceChanged"; the raw fields wait under More details.
 */
export function isLogRow(r: RecordChange): boolean {
  return r.notice !== null && r.notice !== '';
}

/**
 * The diff. A log row (isLogRow) shows its name and its "Will notify" line only - unless raw, under More details, where
 * its fields and what it sends are shown as they are written.
 */
const techIds = new WeakMap<RecordChange, string>();
let techCount = 0;
const techId = (r: RecordChange): string => techIds.get(r) ?? (techIds.set(r, `tech-${++techCount}`), techIds.get(r)!);

/**
 * The fields a package marked technical (ADR 0026 point 21): sent, so an approver can open them, folded by default under one line with the count.
 * The toggle works on the DOM, like the row fold, so a re-render leaves it as the person left it.
 */
function techToggle(w: Words, r: RecordChange, raw: boolean): TemplateResult | typeof nothing {
  const n = raw || (isLogRow(r) && !raw) ? 0 : r.fields.filter((f) => f.technical).length;
  if (n === 0) return nothing;
  const id = techId(r);
  const toggle = (e: Event): void => {
    const button = e.currentTarget as HTMLButtonElement;
    const open = button.getAttribute('aria-expanded') !== 'true';
    button.setAttribute('aria-expanded', open ? 'true' : 'false');
    button.closest('tbody')?.querySelectorAll(`tr[data-tech="${id}"]`).forEach((row) => ((row as HTMLElement).hidden = !open));
  };
  const text = n === 1 ? w.t('diff.technical.fields.one') : w.t('diff.technical.fields.many', { n });
  return html`<tr class="tech-toggle" part="tech-fields"><td colspan="3"><button type="button" class="linkish" part="tech-toggle" aria-expanded="false" @click=${toggle}>${text}</button></td></tr>`;
}

/** One record of the diff: its name, its "Will notify" line when it is a log row, its fields. */
function diffBody(w: Words, r: RecordChange, records: RecordChange[], raw: boolean, opts?: { hidden: boolean; id: string; fold: string }): TemplateResult {
  const { t } = w;
  return html`<tbody class="rec" data-kind=${r.kind} ?hidden=${opts?.hidden === true} id=${opts?.id ?? nothing} data-fold=${opts?.fold ?? nothing}>
          <tr class="rowhead">
            <th scope="rowgroup" colspan="3">${r.displayName && r.kind !== 'added'
              ? html`${r.displayName} <span class="key" part="key">#${recordKeyParts(r.key).join(' · ')}</span>`
              : recordName(w, r, recordKeyParts)}</th>
          </tr>
          ${r.notice && !raw
            ? html`<tr class="notice" part="notice">
                <td colspan="3">${r.notice}</td>
              </tr>`
            : nothing}
          ${raw && r.payload !== null
            ? html`<tr class="notice" part="payload-row">
                <td colspan="3"><details part="payload"><summary>${t('diff.payload')}</summary><pre>${r.payload}</pre></details></td>
              </tr>`
            : nothing}
          ${techToggle(w, r, raw)}
          ${(isLogRow(r) && !raw ? [] : r.fields).map((f) => {
            const before = formatValue(w, f, f.before);
            const after = formatValue(w, f, f.after);
            return html`<tr part="diff-row" data-type=${f.type ?? 'unknown'} ?hidden=${f.technical && !raw} data-tech=${f.technical && !raw ? techId(r) : nothing}>
              <th scope="row" class="fld">${fieldLabel(f)}</th>
              <td part="before" class=${`${f.before === null ? 'none' : 'was'}${before.length > LONG ? ' long' : ''}`}>
                <span class="vh">${t('diff.before.sr')} </span>${shown(w, f, f.before)}
                ${f.now !== undefined
                  ? html`<span class="now-value" part="now" data-now
                      >${f.type === 'masked' ? t('diff.now.masked') : t('diff.now', { value: formatValue(w, f, f.now ?? null) })}</span
                    >`
                  : nothing}
              </td>
              <td part="after" class=${`${f.after === null ? 'none' : 'is'}${after.length > LONG ? ' long' : ''}`}>
                <span class="vh">${t('diff.after.sr')} </span>${shown(w, f, f.after)}
                ${f.ref ? html`<span class="muted ref">(${t('diff.ref', { entity: refWords(records, f.ref) })})</span>` : nothing}
              </td>
            </tr>`;
          })}
        </tbody>`;
}

let foldIds = 0;

/**
 * The rows that only get the app's own change time or person updated (stampedOnly, ADR 0028 §3) and the rows of an entity its package marked
 * technical (ADR 0026 point 28): one fold, two reasons. One line per entity type and reason, a button
 * with the count in its text and aria-expanded, which opens the rows. Every row is in the card; only its place is folded. The toggle
 * works on the DOM, so a re-render of the card leaves it as the person left it.
 */
function stampedFolds(w: Words, rows: RecordChange[]): TemplateResult[] {
  const groups = new Map<string, RecordChange[]>();
  for (const r of rows) {
    const key = `${r.technical ? 'technical' : 'stamped'}|${r.entityLabel ?? r.entity}`;
    groups.set(key, [...(groups.get(key) ?? []), r]);
  }
  return [...groups].map(([key, members]) => {
    const reason = key.slice(0, key.indexOf('|'));
    const entity = key.slice(key.indexOf('|') + 1);
    const id = `stamped-fold-${++foldIds}`;
    const one = members.length === 1;
    const params: Record<string, string | number> = one ? { entity } : { n: members.length, entity };
    const text = reason === 'technical' ? w.t(one ? 'diff.technical.one' : 'diff.technical.many', params) : w.t(one ? 'diff.stamped.one' : 'diff.stamped.many', params);
    const toggle = (e: Event): void => {
      const button = e.currentTarget as HTMLButtonElement;
      const open = button.getAttribute('aria-expanded') !== 'true';
      button.setAttribute('aria-expanded', open ? 'true' : 'false');
      button.closest('table')?.querySelectorAll(`tbody[data-fold="${id}"]`).forEach((b) => ((b as HTMLElement).hidden = !open));
    };
    return html`<tbody class="stamped-fold" part="stamped-fold">
        <tr><td colspan="3"><button type="button" class="linkish" part="stamped-toggle" aria-expanded="false" aria-controls=${members.map((_, i) => `${id}-${i}`).join(' ')} @click=${toggle}>${text}</button></td></tr>
      </tbody>
      ${members.map((r, i) => diffBody(w, r, [r], false, { hidden: true, id: `${id}-${i}`, fold: id }))}`;
  });
}

export function diffTable(w: Words, records: RecordChange[], caption: string, raw = false): TemplateResult {
  const { t } = w;
  const folded = raw ? [] : records.filter((r) => r.stampedOnly || r.technical);
  const shownRecords = records.filter((r) => !folded.includes(r));
  return html`<div class="scroll">
    <table class="diff" part="diff">
      <caption class="vh">${caption}</caption>
      <thead>
        <tr>
          <th scope="col">${t('diff.field')}</th>
          <th scope="col">${t('diff.before')}</th>
          <th scope="col">${t('diff.after')}</th>
        </tr>
      </thead>
      ${shownRecords.map((r) => diffBody(w, r, records, raw))}
      ${stampedFolds(w, folded)}
    </table>
  </div>`;
}

export function effectsBlock(w: Words, c: Change, level: number): TemplateResult | typeof nothing {
  if (c.effects.length === 0) return nothing;
  const { t } = w;
  const applied = c.status === 'applied' || c.status === 'taken-back';
  const heading = applied ? t('effects.did') : isOpen(c.status) ? t('effects.will') : t('effects.not');
  return html`<section class="effects" part="effects" data-sent=${applied ? 'yes' : isOpen(c.status) ? 'planned' : 'no'}>
    <div role="heading" aria-level=${level} class="sub">${heading}</div>
    <ul>
      ${c.effects.map((e) => html`<li>${e.text || e.kind}</li>`)}
    </ul>
    ${c.deliveryNote ? html`<p class="reason" part="delivery-note">${c.deliveryNote}</p>` : nothing}
  </section>`;
}

/**
 * Where it stands, once, by the buttons (product map §3): "Waiting for you · 0 of 2 approvals · it moves money", and on
 * the last vote "Approving applies it now"; someone else's turn says who when the server can (approverNames), else how
 * many more. A decided one says its status and what happened.
 */
export function statusLine(t: T, c: Change, explain: string | null): TemplateResult {
  const s = shownStatus(c);
  const bits: string[] = [];
  if (s === 'waiting') {
    const left = Math.max(1, c.requiredApprovals - c.approvals);
    if (c.can.approve) {
      bits.push(t('status.waiting.you'));
      bits.push(c.requiredApprovals <= 1 ? t('line.needed.one') : t('line.count', { given: c.approvals, required: c.requiredApprovals }));
      const policy = c.whyYou ? (`line.policy.${c.whyYou.code}` as MessageKey) : null;
      if (policy && t(policy) !== policy) bits.push(t(policy));
      // Only when the server says the last approval applies it; a host that applies by hand never reads it.
      if (left === 1 && c.appliesOnApprove) bits.push(t('line.applies-now'));
    } else {
      const names = c.approverNames?.filter((n) => n !== c.author.person) ?? [];
      bits.push(names.length > 0 ? t('line.waiting-for', { names: names.join(t('line.or')) }) : statusText(t, c));
      bits.push(t(left === 1 ? 'line.more.one' : 'line.more.many', { n: left }));
    }
  } else {
    bits.push(statusText(t, c));
    if (explain) bits.push(explain);
  }
  const [first, ...rest] = bits;
  // A decided one's last words are what happened (the server's outcome, else the window's): part=reason, as before.
  return html`<p class="status-line" part="status-line" data-status=${s}><span class="pill" part="status" data-status=${s}>${first}</span>${rest.map(
    (b, i) => html`<span class="sep" aria-hidden="true"> · </span>${s !== 'waiting' && explain && i === rest.length - 1
      ? html`<span class="said" part="reason" data-status=${c.status}>${b}</span>`
      : html`<span>${b}</span>`}`,
  )}</p>`;
}

/** After a decision: who decided, when, and what they said - under "Decision" (not "Approvals 0 of 1"). */
export function decisionBlock(t: T, c: Change, level: number): TemplateResult | typeof nothing {
  if (c.decisions.length === 0) return nothing;
  return html`<section class="approvals" part="decisions">
    <div role="heading" aria-level=${level} class="sub">${t('decision.heading')}</div>
    <ul class="decisions">
      ${c.decisions.map(
        (d) => html`<li data-decision=${d.decision}>
          <span class=${d.decision === 'approve' ? 'ok' : 'no'} aria-hidden="true">${d.decision === 'approve' ? '✓' : '✕'}</span>
          ${t(d.decision === 'approve' ? 'decision.approve' : 'decision.reject', { by: d.by })}${d.askedQuestions > 0
            ? html` · ${t(d.askedQuestions === 1 ? 'decision.asked.one' : 'decision.asked.many', { n: d.askedQuestions })}`
            : nothing}${d.selfApprovalInDevelopment ? html` · <span class="self-approval" part="self-approval">${t('decision.self-approval')}</span>` : nothing}
          ${d.at ? html`<time class="muted" datetime=${d.at}>${formatWhen(d.at)}</time>` : nothing}
          ${d.reason ? html`<span class="muted">${t('reason.label')}</span> <q class="why-not">${d.reason}</q>` : nothing}
        </li>`,
      )}
    </ul>
  </section>`;
}

/** One line of the diff for the compact card, always visible: "Stock 100 → 200". */
export function diffLine(w: Words, c: Change): TemplateResult | typeof nothing {
  const rows = c.records.filter((x) => !isLogRow(x) && !x.stampedOnly); // a log row is said by its "Will notify" line, never as a value
  const r = rows.find((x) => x.kind === 'modified' && x.fields.length > 0) ?? rows.find((x) => x.fields.length > 0);
  const f = r?.fields.find((x) => x.after !== null || x.before !== null);
  if (!r || !f) return nothing;
  const from = f.before === null ? null : formatValue(w, f, f.before);
  return html`<p class="diff-line" part="diff-line"><span class="fld">${fieldLabel(f)}</span> ${from !== null ? html`<span class="was">${from}</span> → ` : nothing}<span class="is">${formatValue(w, f, f.after)}</span></p>`;
}

/** Dates in the browser's zone (design §10); the diff's date and time values use the same format (formatInstant). */
export function formatWhen(iso: string): string {
  return formatInstant(iso) ?? '';
}
