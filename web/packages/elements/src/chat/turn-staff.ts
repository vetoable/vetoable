// One assistant turn in the staff chat (spec §4, 14.12): one block in a fixed order whatever order its parts came in -
// (1) the answer in the AI's serif voice, or while it works one live line in its place; (2) this turn's proposals as
// compact cards that say where they stand in a sentence; (3) a rule's refusal as a red line, seen without opening
// anything; (4) the work as one quiet line, its tool chips only when opened. The model is told to name records, never
// ids (ADR 0013); if it writes this turn's proposal id anyway, the id becomes a link chip titled with the card.
import { emphasis } from './emphasis.js';
import { html, nothing, type TemplateResult } from 'lit';
import type { ChatMessage, ChatPart } from '@vetoable/client';
import '../change/vetoable-change.js';
import type { MessageKey, Params } from '../messages.js';

type T = (key: MessageKey, params?: Params) => string;

/** Tools that only read; any other tool of the toolset proposes a change. */
const READS = new Set(['describe_model', 'describe_entity', 'query', 'get', 'ask_user']);

/** "CatalogItem" -> "catalog item": an entity as words in a sentence. */
export function entityWords(entity: string): string {
  return entity
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/[_-]+/g, ' ')
    .trim()
    .toLowerCase();
}

/** The live line while the turn works: what the last tool is doing ("Working… checking the catalog item"). */
export function workingLine(t: T, steps: readonly ChatPart[]): string {
  const last = steps[steps.length - 1];
  if (!last) return t('chat.working');
  if (last.name === 'describe_model') return t('chat.working.model');
  if (READS.has(last.name ?? '')) return last.summary ? t('chat.working.entity', { entity: entityWords(last.summary) }) : t('chat.working.reads');
  return t('chat.working.change');
}

/** The work, done, in one line: what it last looked at, and how many steps ("Checked the catalog item · 3 steps"). */
export function workLine(t: T, steps: readonly ChatPart[]): string {
  const read = [...steps].reverse().find((s) => READS.has(s.name ?? '') && s.name !== 'ask_user');
  const what = read
    ? read.name === 'describe_model'
      ? t('chat.work.model')
      : read.summary
        ? t('chat.work.entity', { entity: entityWords(read.summary) })
        : t('chat.work.reads')
    : steps.some((s) => !READS.has(s.name ?? ''))
      ? t('chat.work.change')
      : t('chat.work.other');
  return `${what} · ${t(steps.length === 1 ? 'chat.work.steps.one' : 'chat.work.steps.many', { n: steps.length })}`;
}

/** A text split around this turn's proposal ids: plain strings and the ids found, in order. Other ids stay text. */
export function splitIds(text: string, ids: readonly string[]): (string | { id: string })[] {
  if (ids.length === 0) return [text];
  const escaped = ids.map((id) => id.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'));
  const out: (string | { id: string })[] = [];
  let at = 0;
  for (const m of text.matchAll(new RegExp(escaped.join('|'), 'gi'))) {
    if (m.index! > at) out.push(text.slice(at, m.index));
    out.push({ id: ids.find((id) => id.toLowerCase() === m[0].toLowerCase())! });
    at = m.index! + m[0].length;
  }
  if (at < text.length) out.push(text.slice(at));
  return out;
}

export interface TurnContext {
  t: T;
  /** Who it is, for the screen reader: "Assistant". */
  who: string;
  aiLabel: string;
  /** The turn is still being worked on: its answer is the live line. */
  live: boolean;
  expanded: boolean;
  toggle: () => void;
  /** A proposal's card title once read, else null. */
  title: (changeId: string) => string | null;
  open: (changeId: string) => void;
  /** The suggestion's place in the console, when this chat is outside it; null inside the console. */
  inInbox: ((changeId: string) => string) | null;
}

/** The parts of a turn by kind, in the order they came, whichever message carried them. */
export function partsOf(messages: readonly ChatMessage[]) {
  const all = messages.flatMap((m) => m.parts);
  const of = (k: string) => all.filter((p) => p.kind === k);
  const refs = [...new Set(of('change-ref').map((p) => p.changeSetId).filter((x): x is string => !!x))];
  return { texts: of('text'), notices: of('notice'), refs, steps: of('step'), refused: of('refused') };
}

/**
 * A notice in people's words (rehearsal 4): a suggestion of this conversation was decided - "Your suggestion “Change price ·
 * Adventurer GPS Watch” was applied.", named by its card once read; else the server's words. Never the model's text.
 */
export function noticeText(x: Pick<TurnContext, 't' | 'title'>, n: ChatPart): string {
  // The server marks its notices itself and sends people's words; nothing here reads a text's prefix.
  if (!n.changeSetId || !n.status) return n.text ?? '';
  const key = `chat.notice.what.${n.status}` as MessageKey;
  const what = x.t(key);
  const title = x.title(n.changeSetId)?.replace(/\s*·?\s*#[^\s·]+$/, '');
  return title && what !== key ? x.t('chat.notice.change', { title, what }) : (n.text ?? '');
}

export function staffTurn(x: TurnContext, messages: readonly ChatMessage[]): TemplateResult {
  const { t } = x;
  const p = partsOf(messages);
  const text = (part: ChatPart) =>
    html`<p class="text" part="chat-text">${splitIds(part.text ?? '', p.refs).map((s) =>
      typeof s === 'string'
        ? emphasis(s)
        : html`<button type="button" class="ref-chip" part="change-link" @click=${() => x.open(s.id)}>↗ ${x.title(s.id) ?? t('chat.change-link')}</button>`,
    )}</p>`;
  const line = workingLine(t, p.steps);
  const [head, tail = ''] = line.split('…');
  const answer = x.live
    ? html`<p class="working" part="chat-working" aria-live="polite" data-text=${line}>${head}<span class="vh">…</span><span class="dots" aria-hidden="true"><span>.</span><span>.</span><span>.</span></span>${tail}</p>`
    : p.texts.length > 0
      ? p.texts.map(text)
      : nothing;
  return html`<div class="msg turn" data-role="assistant" data-state=${x.live ? 'working' : 'done'} part="message bubble-ai" aria-live=${x.live ? 'off' : nothing}>
    <span class="mark" role="img" aria-label=${x.aiLabel}>✦</span>
    <div class="said">
      <span class="vh">${x.who}: </span>
      ${p.notices.map((n) => (noticeText(x, n) ? html`<p class="notice" part="chat-notice">${noticeText(x, n)}</p>` : nothing))}
      <div class="answer" part="chat-answer">${answer}</div>
      ${p.refs.length > 0
        ? html`<div class="cards">${p.refs.map(
            (id) => html`<vetoable-change
              class="ref"
              compact
              status-sentence
              heading-level="3"
              change-id=${id}
              exportparts="card,title,status,status-sentence,diff,actions,button,button-primary,agent-work,run-link"
            >${x.inInbox ? html`<a slot="actions-extra" class="in-inbox" part="open-in-inbox" href=${x.inInbox(id)}>${t('chat.open-in-inbox')} ↗</a>` : nothing}</vetoable-change>`,
          )}</div>`
        : nothing}
      ${p.refused.map((r) => html`<p class="refused" part="chat-refused">✕ ${t('chat.refused', { text: r.text ?? '' })}</p>`)}
      ${p.steps.length > 0 && !x.live
        ? html`<div class="work" part="chat-work">
            <button type="button" class="work-line" aria-expanded=${x.expanded ? 'true' : 'false'} @click=${x.toggle}>
              ${workLine(t, p.steps)} <span aria-hidden="true">${x.expanded ? '▾' : '▸'}</span>
            </button>
            ${x.expanded
              ? html`<div class="steps">${p.steps.map(
                  (s) => html`<span class="step" part="chat-step"><span class="fn">${s.name ?? ''}</span>${s.summary ? html` ${s.summary}` : ''}</span>`,
                )}</div>`
              : nothing}
          </div>`
        : nothing}
    </div>
  </div>`;
}
