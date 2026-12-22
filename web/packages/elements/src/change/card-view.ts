// What the card shows, without anything that acts (product map §3, spec §4): what → why → who asked → what will change →
// where it stands by the buttons; the rest under More details (how the assistant got here, the effect codes). The
// buttons stay in vetoable-change.ts, next to the one method that runs a decision in its click.
import { html, nothing, type TemplateResult } from 'lit';
import type { MetaExtension, Change, ConnectionState, ServerText } from '@vetoable/client';
import type { MessageKey } from '../messages.js';
import { quietTitle, reasonLine, type Words } from './describe.js';
import { decisionBlock, diffHeading, diffLine, diffTable, effectsBlock, formatWhen, isLogRow, statusLine } from './parts.js';
import { time } from '../shared.js';
import { summaryOf } from './describe.js';
import { statusSentence } from './sentence.js';

export interface CardWords extends Words {
  server: (text: ServerText) => string;
  level: number;
  subLevel: number;
  /** Shows or hides the assistant's steps in place (vetoable-open-run first, which a host may take over). */
  openRun: (runId: string) => void;
  /** The steps are open in place. */
  runOpen: boolean;
  /** Opens another change (a pending twin, ADR 0020 §4) the way any change is opened (vetoable-open). */
  openChange: (changeId: string) => void;
  /** The console extensions /meta lists (ADR 0026): the ones with a cardElement fill the instructions slot for their cardSource. */
  extensions: MetaExtension[];
  /** The extension's module is loaded and its element defined (loading starts on the first ask; the card draws again when it is). */
  extensionReady: (x: MetaExtension) => boolean;
}

type Ref = Change['instructions'][number];

/** The card's instructions by source: [source, refs]. */
function bySource(c: Change): [string, Ref[]][] {
  const groups = new Map<string, Ref[]>();
  for (const r of c.instructions) groups.set(r.source, [...(groups.get(r.source) ?? []), r]);
  return [...groups];
}

const slotFor = (w: CardWords, source: string): MetaExtension | undefined => w.extensions.find((x) => x.cardSource === source && x.cardElement);

/**
 * The slot (ADR 0026): for each source of the added instructions a run used, the element of the console extension that says it for itself
 * ("Used 1 lesson"), given the refs and the change's id. A source with no such extension is said in More details, neutrally.
 */
export function instructionSlots(w: CardWords, c: Change): TemplateResult | typeof nothing {
  const shown = bySource(c).map(([source, refs]) => {
    const x = slotFor(w, source);
    if (!x || !w.extensionReady(x)) return nothing;
    const el = document.createElement(x.cardElement!) as HTMLElement & { refs?: Ref[] };
    el.setAttribute('change-id', c.id);
    el.refs = refs;
    return html`<div class="instructions-slot" part="instructions-slot" data-source=${source}>${el}</div>`;
  });
  return shown.some((s) => s !== nothing) ? html`${shown}` : nothing;
}

/** What More details says for a source with no extension: the count and the source, never the ids or the text. */
function neutralInstructions(w: CardWords, c: Change): string | null {
  const rest = bySource(c).filter(([source]) => !slotFor(w, source));
  if (rest.length === 0) return null;
  const n = rest.reduce((sum, [, refs]) => sum + refs.length, 0);
  return w.t(n === 1 ? 'instructions.neutral.one' : 'instructions.neutral.many', { n, list: rest.map(([source]) => source).join(', ') });
}

/**
 * Another pending change by the same author with the same diff (ADR 0020 §4): an amber line, the server's words, its
 * link words ("card from 7 Dec") opening the oldest twin. On the card and the compact card alike.
 */
export function samePendingLine(w: CardWords, c: Change): TemplateResult | typeof nothing {
  if (c.status !== 'waiting' || c.samePending.length === 0 || !c.samePendingText) return nothing;
  const text = w.server(c.samePendingText);
  const words = String(c.samePendingText.params?.['link'] ?? '');
  const at = words ? text.indexOf(words) : -1;
  const oldest = c.samePending[0]!.id;
  const link = html`<button type="button" class="linkish" part="same-pending-link" @click=${() => w.openChange(oldest)}>${at >= 0 ? words : text}</button>`;
  return html`<p class="note warn same" role="note" part="same-pending" data-same-pending>${at >= 0
    ? html`${text.slice(0, at)}${link}${text.slice(at + words.length)}`
    : link}</p>`;
}

export function banner(w: Words, connection: ConnectionState): TemplateResult | typeof nothing {
  if (connection === 'offline') return html`<p class="banner" role="status">${w.t('connection.offline')}</p>`;
  if (connection === 'reconnecting') return html`<p class="banner" role="status">${w.t('connection.reconnecting')}</p>`;
  return nothing;
}

/** The actions the console was told about: once per action on a page. */
const toldDeveloper = new Set<string>();

/**
 * Why the assistant proposes it, first under the title: the change's summary (its free-text reason, from the server).
 * When the app passed none, the approver reads a quiet "No reason given" - only on the change's own answer, which
 * carries it - and the developer gets the advice once per action, in the console.
 */
function whyLine(w: CardWords, c: Change): TemplateResult | typeof nothing {
  if (c.summary) return html`<p class="why-line" part="summary">${c.summary}</p>`;
  if (c.detail !== 'own') return nothing;
  if (!toldDeveloper.has(c.action)) {
    toldDeveloper.add(c.action);
    console.warn(`[vetoable] change ${c.id} (${c.action}) has no reason: pass a free-text reason argument when proposing, so approvers see why it was asked for.`);
  }
  return html`<p class="why-line hint" part="summary" data-missing>${w.t('card.no-reason')}</p>`;
}

/** The header: what (the title), why (the reason), who asked and when. Where it stands is said once, by the buttons. */
export function header(w: CardWords, c: Change, compact = false, sentence = false): TemplateResult {
  const { t } = w;
  return html`<header class="head">
    <div id="title" class="title" part="title" role="heading" aria-level=${w.level}>${quietTitle(w, c)}</div>
    ${compact ? nothing : whyLine(w, c)}
    <div class="meta">
      ${(() => {
        const when = c.createdAt
          ? // The date stays with the piece before it: "· 4d" is never alone on a line (review 15.12).
            html`&nbsp;<span class="when" aria-hidden="true">·&nbsp;${time(c.createdAt, true)}</span><span class="vh">&nbsp;${t('asked.at', { when: formatWhen(c.createdAt) })}</span>`
          : nothing;
        return html`<span class="piece">${t('asked.by')} <b>${c.author.person}</b>${c.author.via ? nothing : when}</span>
          ${c.author.via
            ? html`<span class="piece">${t('asked.through')} <span class="spark" role="img" aria-label=${t('ai.badge.label')}>✦</span> <b>${c.author.via}</b>${when}</span>`
            : nothing}`;
      })()}
    </div>
    ${compact
      ? html`${(() => {
          const line = summaryOf(w, c);
          return line ? html`<p class="compact-line">${reasonLine(line, 'reason-text')}</p>` : nothing;
        })()} ${diffLine(w, c)}`
      : nothing}
    ${sentence
      ? (() => {
          const line = statusSentence(t, c);
          return html`<p class="status-line" part="status-sentence" data-tone=${line.tone}>${line.text}</p>`;
        })()
      : nothing}
    ${samePendingLine(w, c)}
  </header>`;
}

/**
 * How the assistant got here, quietly, in names only (the server's agentWork): "From a chat · 9 steps · read Order · used
 * get, refunds_issue · a rule refused something on the way", and the run itself beside it when this person may see it.
 */
export function agentWorkLine(w: CardWords, c: Change): TemplateResult | typeof nothing {
  const { t } = w;
  const o = c.agentWork;
  if (!o && !c.runId) return nothing;
  const bits: string[] = [];
  if (o) {
    const by = `agentWork.${o.startedBy}` as MessageKey;
    bits.push(t(by) === by ? o.startedBy : t(by));
    if (o.steps !== null) bits.push(t(o.steps === 1 ? 'agentWork.steps.one' : 'agentWork.steps.many', { n: o.steps }));
    if (o.entitiesRead.length > 0) bits.push(t('agentWork.read', { list: o.entitiesRead.join(', ') }));
    if (o.tools.length > 0) bits.push(t('agentWork.used', { list: o.tools.join(', ') }));
    if (o.refused) bits.push(t('agentWork.refused'));
  }
  return html`<p class="agent-work" part="agent-work">
    ${bits.length > 0 ? html`<span class="muted" data-refused=${o?.refused ? 'yes' : 'no'}>${bits.join(' · ')}</span>` : nothing}
    ${c.runId
      ? html`<button type="button" class="linkish" part="run-link" aria-expanded=${w.runOpen ? 'true' : 'false'} @click=${() => w.openRun(c.runId!)}>${w.runOpen ? t('more.run.hide') : t('card.run')}</button>`
      : nothing}
  </p>
  ${c.runId && w.runOpen ? html`<vetoable-agent-run class="steps-here" part="run" run-id=${c.runId} heading-level=${w.subLevel}></vetoable-agent-run>` : nothing}`;
}

/**
 * The outcome, as the system decided it: the server's statusReason (data-changed, expired, refused, ...) when it sent one,
 * else the window's sentence for the status. Never labelled as a person's reason - what people typed is on their
 * decisions (ADR 0016 §19, QA pass 6 P18).
 */
export function explanation(w: CardWords, c: Change): string | null {
  if (c.status === 'waiting') return null;
  const key = `explain.${c.status}` as MessageKey;
  const text = c.statusReason ? w.server(c.statusReason) : w.t(key);
  return text === key ? null : text;
}

/** Where it stands, by the buttons: the one status line. */
export function where(w: CardWords, c: Change): TemplateResult {
  return statusLine(w.t, c, explanation(w, c));
}

/** Opening More details brings what opened into view, in whatever scrolls around the card (a dialog, the chat's lane). */
export function revealOpened(e: Event): void {
  const d = e.currentTarget as HTMLDetailsElement;
  if (!d.open) return;
  const inside = d.querySelector(':scope > :not(summary)') ?? d;
  inside.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
}

/** More details: how the assistant got here (its steps open here), the effect codes, the event log's raw rows. Folded. */
export function more(w: CardWords, c: Change, folded = true): TemplateResult | typeof nothing {
  const work = agentWorkLine(w, c);
  const added = neutralInstructions(w, c);
  const codes = [...new Set(c.effects.map((e) => e.kind))];
  const log = c.records.filter(isLogRow);
  if (work === nothing && added === null && codes.length === 0 && log.length === 0) return nothing;
  const inside = html`<div class="more-inside">${work}${added ? html`<p class="muted" part="instructions">${added}</p>` : nothing}
    ${codes.length > 0 ? html`<p class="codes" part="codes"><span class="muted">${w.t('more.codes')}:</span> ${codes.map((k) => html`<code>${k}</code> `)}</p>` : nothing}
    ${log.length > 0
      ? html`<div class="log-rows" part="log-rows"><p class="muted">${w.t('more.log')}</p>${diffTable(w, log, w.t('more.log'), true)}</div>`
      : nothing}</div>`;
  // In the compact card it is already inside its one More details: not folded twice.
  return folded
    ? html`<details class="more" part="more" @toggle=${revealOpened}><summary>${w.t('card.details')} ▸</summary>${inside}</details>`
    : html`<div class="more" part="more">${inside}</div>`;
}

/** What will change, what happens after, and - once decided - the Decision. */
export function body(w: CardWords, c: Change): TemplateResult {
  const { t } = w;
  const heading = diffHeading(t, c.status);
  // Someone with the right but no way back reads why Take back is not offered (noTakeBack, ADR 0016 §18).
  const noBack = c.can.revert && !c.canTakeBack && c.noTakeBack ? w.server(c.noTakeBack) : null;
  const trial = c.isTrial ? html`<p class="note" role="note" part="trial-note" data-trial><span class="pill trial">${t('badge.trial')}</span> ${c.trialNote ? w.server(c.trialNote) : t('trial.no-apply')}</p>` : nothing;
  return html`${trial}${c.outOfDate ? html`<p class="note warn" role="note" data-out-of-date>${t('out-of-date')}</p>` : nothing}
    <div class="sub" role="heading" aria-level=${w.subLevel}>${heading}</div>
    ${diffTable(w, c.records, heading)} ${c.hasHiddenChanges ? html`<p class="hidden-note">${t('diff.hidden')}</p>` : nothing}
    ${effectsBlock(w, c, w.subLevel)} ${decisionBlock(t, c, w.subLevel)}
    ${instructionSlots(w, c)}
    ${noBack ? html`<p class="reason" part="no-take-back">${noBack}</p>` : nothing}`;
}
