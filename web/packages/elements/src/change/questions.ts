// Questions about a suggestion (ADR 0023, visual spec §4): the thread under the decision row of the full card. This file is
// the data side as a Lit reactive controller - the thread, the box, the one write - and the views. The rules the views keep:
//  * the thread sits after the decision row in the DOM (the card renders it last), never between the diff and the buttons;
//  * an answer is plain text: Lit's text bindings only, never unsafeHTML, no link, no markdown; the answer block holds no
//    button and no anchor - Approve and Reject exist only in the decision row (ADR 0023 rule 5);
//  * the box exists only while the server says canAsk; after a decision the thread stays and says it is closed.
// Asking is one write, from the person's own Enter or Send (U10); a retry sends the same client id, so the server never
// answers or counts it twice.
import { html, nothing, type TemplateResult } from 'lit';
import type { ReactiveController, ReactiveControllerHost } from 'lit';
import { ApiError, withGesture, type Change, type GuardedClient, type Meta, type QuestionFact, type QuestionTurn } from '@vetoable/client';
import type { MessageKey } from '../messages.js';
import { statusLabel } from './parts.js';
import { entityWords } from './describe.js';
import type { CardWords } from './card-view.js';

const MAX_TEXT = 1000;
const POLL_ANSWERING_MS = 4000;
const newId = () => (typeof crypto !== 'undefined' && 'randomUUID' in crypto ? crypto.randomUUID() : `q-${Date.now()}-${Math.random().toString(36).slice(2)}`);

/** A question on its way, or one that failed and may be sent again as it was. */
interface Outgoing {
  id: string;
  text: string;
  error: string | null;
}

export interface ThreadDeps {
  api: () => GuardedClient;
  errorText: (e: unknown) => { text: string };
  /** The card re-reads itself: its count and its right to ask moved. */
  reloadChange: () => void;
  t: (key: MessageKey, params?: Record<string, string | number>) => string;
}

export class QuestionThread implements ReactiveController {
  open = false;
  turns: QuestionTurn[] = [];
  loading = false;
  loadError: string | null = null;
  outgoing: Outgoing | null = null;
  sending = false;
  draft = '';
  private watching: string | null = null;
  private loadedFor: string | null = null;
  private off: (() => void) | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  /** Redraws the "2 min ago" words once a minute while the thread is open. */
  private clock: ReturnType<typeof setInterval> | null = null;

  constructor(
    private readonly host: ReactiveControllerHost,
    private readonly deps: ThreadDeps,
  ) {
    host.addController(this);
  }

  /** Follow this change's thread (or nothing). A new change starts closed and empty. */
  follow(id: string | null): void {
    if (id === this.watching) return;
    this.stop();
    this.watching = id;
    this.loadedFor = null;
    this.turns = [];
    this.open = false;
    this.outgoing = null;
    this.draft = '';
    this.loadError = null;
    if (id) this.off = this.deps.api().onQuestion((changed) => changed === this.watching && this.open && void this.load());
    this.host.requestUpdate();
  }

  hostConnected(): void {
    if (this.watching && !this.off) {
      const id = this.watching;
      this.watching = null;
      this.follow(id);
    }
  }

  hostDisconnected(): void {
    this.stop();
  }

  private stop(): void {
    this.off?.();
    this.off = null;
    if (this.timer) clearTimeout(this.timer);
    this.timer = null;
    this.stopClock();
  }

  private stopClock(): void {
    if (this.clock) clearInterval(this.clock);
    this.clock = null;
  }

  toggle(): void {
    this.open = !this.open;
    this.stopClock();
    if (this.open) this.clock = setInterval(() => this.host.requestUpdate(), 60_000);
    if (this.open && this.loadedFor !== this.watching) void this.load();
    this.host.requestUpdate();
  }

  /** Read the whole thread (a read: no gesture), page by page up to a limit. */
  async load(): Promise<void> {
    const id = this.watching;
    if (!id) return;
    this.loading = this.turns.length === 0;
    this.host.requestUpdate();
    try {
      const all: QuestionTurn[] = [];
      let cursor: string | null = null;
      for (let i = 0; i < 10; i++) {
        const page = await this.deps.api().listQuestions(id, { cursor, limit: 100 });
        all.push(...page.items);
        cursor = page.next;
        if (!cursor) break;
      }
      if (id !== this.watching) return;
      this.turns = all;
      this.loadedFor = id;
      this.loadError = null;
    } catch (e) {
      if (id !== this.watching) return;
      this.loadError = e instanceof ApiError && e.status === 404 ? this.deps.t('questions.error.load') : this.deps.errorText(e).text;
    } finally {
      if (id === this.watching) {
        this.loading = false;
        this.host.requestUpdate();
        this.watchAnswering();
      }
    }
  }

  /** A turn still being answered (maybe by someone else): read again in a moment; the stream's event usually comes first. */
  private watchAnswering(): void {
    if (this.timer) clearTimeout(this.timer);
    this.timer = null;
    if (this.open && this.turns.some((q) => q.answerState === 'answering')) this.timer = setTimeout(() => void this.load(), POLL_ANSWERING_MS);
  }

  /** The person's Enter in the box, or a click on Send (a submit is never a gesture: see the guard). */
  submit(e: Event): void {
    if (e instanceof KeyboardEvent && (e.key !== 'Enter' || e.shiftKey || e.isComposing)) return;
    e.preventDefault();
    const text = this.draft.trim();
    if (!text || this.sending) return;
    if (text.length > MAX_TEXT) {
      this.outgoing = { id: newId(), text, error: this.deps.t('questions.error.too-long') };
      this.host.requestUpdate();
      return;
    }
    // The same text after a failure is the same question: it keeps its id, so the server never runs it twice.
    const again = this.outgoing?.error && this.outgoing.text === text;
    this.deliver(e, again ? { ...this.outgoing!, error: null } : { id: newId(), text, error: null });
  }

  /** The one write, inside the gesture that asked for it; the call starts before any await (U10). */
  private deliver(e: Event, out: Outgoing): void {
    const id = this.watching;
    if (!id) return;
    this.outgoing = out;
    this.sending = true;
    this.host.requestUpdate();
    let call: Promise<QuestionTurn>;
    try {
      call = withGesture(e, () => this.deps.api().askQuestion(id, out.id, out.text));
    } catch (err) {
      call = Promise.reject(err);
    }
    call
      .then(
        (turn) => {
          if (id !== this.watching) return;
          this.turns = [...this.turns.filter((q) => q.id !== turn.id), turn].sort((a, b) => a.seq - b.seq);
          this.loadedFor = id;
          this.outgoing = null;
          this.draft = '';
          this.deps.reloadChange();
          // The answer's start in view: the question at the top of what scrolls around the card, the answer under it -
          // not its last line by the box (rehearsal 2).
          void this.host.updateComplete.then(() => this.reveal(turn.id));
        },
        (err: unknown) => {
          if (id !== this.watching) return;
          this.outgoing = { ...out, error: this.failedText(err) };
          // Decided in the meantime, or the limit: the card re-reads, so it says what it now is.
          if (err instanceof ApiError && (err.status === 409 || err.status === 429)) this.deps.reloadChange();
        },
      )
      .finally(() => {
        this.sending = false;
        this.host.requestUpdate();
        this.watchAnswering();
        // The box was disabled while the question was away, so focus fell to the page: bring it back for the next one.
        void this.host.updateComplete.then(() => this.focusBox());
      });
  }

  /** The box: a field with the round Send inside, like the chat's. The one write is run only from its own Enter or click. */
  box(w: CardWords, offline: boolean): TemplateResult {
    const { t } = w;
    const out = this.outgoing;
    return html`<form class="q-box" part="question-form" @submit=${(e: SubmitEvent) => e.preventDefault()}>
      <label class="vh" for="q-input">${t('questions.input')}</label>
      <div class="q-field">
        <textarea
          id="q-input"
          rows="2"
          maxlength=${MAX_TEXT + 200}
          data-action="askQuestion"
          placeholder=${t('questions.placeholder')}
          .value=${this.draft}
          ?disabled=${offline || this.sending}
          @input=${(e: InputEvent) => (this.draft = (e.target as HTMLTextAreaElement).value)}
          @keydown=${(e: KeyboardEvent) => this.submit(e)}
        ></textarea>
        <button type="button" class="q-send" part="question-send" data-action="askQuestion" aria-label=${t('questions.send')} ?disabled=${offline || this.sending} @click=${(e: Event) => this.submit(e)}>
          <span aria-hidden="true">↑</span>
        </button>
      </div>
      ${out?.error ? html`<p class="q-error" role="alert" part="question-error">${out.error}</p>` : nothing}
    </form>`;
  }

  private reveal(id: string): void {
    const root = (this.host as unknown as { renderRoot?: ParentNode }).renderRoot;
    root?.querySelector<HTMLElement>(`.q-turn[data-id="${CSS.escape(id)}"]`)?.scrollIntoView({ block: 'start' });
  }

  /** Focus in the box, when there is one (after a decision it is gone). */
  private focusBox(): void {
    const root = (this.host as unknown as { renderRoot?: ParentNode }).renderRoot;
    root?.querySelector<HTMLTextAreaElement>('#q-input')?.focus({ preventScroll: true });
  }

  /** Calm words for what the server refused: decided (409), the limit (429), the assistant is away (503). */
  private failedText(err: unknown): string {
    if (err instanceof ApiError) {
      const key = err.status === 409 ? 'decided' : err.status === 429 ? 'limit' : err.status === 503 ? 'unavailable' : null;
      if (key) return this.deps.t(`questions.error.${key}` as MessageKey);
    }
    return this.deps.errorText(err).text;
  }
}

// ---- views -----------------------------------------------------------------------------------------------------------

/** Who may see the thread at all (spec, "Visibility"): staff, and only when /meta says the server has the feature. */
export function mayAsk(meta: Meta | null): boolean {
  return !!meta && meta.features.ask === true && !!meta.me && meta.me.staff;
}

/** "2 min ago", from the clock the card was drawn with. */
export function whenWords(t: CardWords['t'], iso: string, now = Date.now()): string {
  const at = new Date(iso).getTime();
  if (Number.isNaN(at)) return '';
  const s = Math.max(0, Math.round((now - at) / 1000));
  if (s < 60) return t('questions.when.now');
  if (s < 3600) return t('questions.when.min', { n: Math.floor(s / 60) });
  if (s < 86400) return t('questions.when.hour', { n: Math.floor(s / 3600) });
  return t('questions.when.day', { n: Math.floor(s / 86400) });
}

/** A field in people's words: the server's label, else its name split into words ("AvailableStock" → "Available stock"). */
function fieldWords(f: QuestionFact): string {
  return f.fieldLabel || (f.field ? entityWords(f.field).replace(/ (\S)/g, (_, c: string) => ` ${c.toLowerCase()}`) : '');
}

/**
 * The record, as the card names it (rehearsal 3): "Adventurer GPS Watch · #99" by its name, else "Catalog item #99" by its
 * entity's label - never the class name.
 */
export function factText(f: QuestionFact): string {
  const key = f.key ? `#${f.key}` : null;
  const what = f.recordName ? [f.recordName, key].filter(Boolean).join(' · ') : [f.entity ? entityWords(f.entity, f.entityLabel) : null, key].filter(Boolean).join(' ');
  const field = f.field ? ` · ${fieldWords(f)}${f.value !== null ? ` ${f.value}` : ''}` : f.value !== null ? ` ${f.value}` : '';
  return `${what || f.tool}${field}`.trim();
}

const CHIPS = 3;
const FIELDS_PER_CHIP = 3;

/**
 * The facts, one chip per record, in the card's words: "Adventurer GPS Watch · #99 · Available stock 100 · Max stock
 * threshold 200" (up to three fields), at most three chips, and how many facts are left for "+N more". A field that only
 * repeats the key ("Id 99" of #99) or the name already in the chip ("Name Adventurer GPS Watch") says nothing new.
 */
export function factChips(facts: readonly QuestionFact[]): { chips: string[]; more: number } {
  const groups = new Map<string, QuestionFact[]>();
  for (const f of facts) {
    if (f.field && f.key !== null && f.value === f.key) continue;
    if (f.field && f.recordName && f.value === f.recordName) continue;
    const id = `${f.entity ?? ''}\u0000${f.key ?? ''}`;
    const g = groups.get(id);
    if (g) g.push(f);
    else groups.set(id, [f]);
  }
  const chips: string[] = [];
  let more = 0;
  for (const g of groups.values()) {
    if (chips.length >= CHIPS) {
      more += g.length;
      continue;
    }
    const head = factText({ ...g[0]!, field: null, value: null });
    const fields = g.filter((f) => f.field || f.value !== null);
    const shown = fields.slice(0, FIELDS_PER_CHIP).map((f) => (f.field ? `${fieldWords(f)}${f.value !== null ? ` ${f.value}` : ''}` : f.value!));
    more += fields.length - shown.length;
    chips.push([head, ...shown].join(' · '));
  }
  return { chips, more };
}

function capital(s: string): string {
  return s.charAt(0).toUpperCase() + s.slice(1);
}

/** The assistant's explanation: a plate with its mark, a label, plain text, the facts as chips, one line of framing. No button, no link. */
function answerBlock(w: CardWords, q: QuestionTurn): TemplateResult {
  const { t } = w;
  const a = q.answer!;
  return html`<div class="answer" part="question-answer">
    <span class="mark" aria-hidden="true">✦</span>
    <div class="body">
      <p class="eyebrow">${t('questions.answer.label')}</p>
      <p class="said">${a.text}</p>
      ${(() => {
        const { chips, more } = factChips(a.facts);
        return chips.length > 0
          ? html`<ul class="facts" aria-label=${t('questions.facts')}>
              ${chips.map((c) => html`<li><code class="fact">${c}</code></li>`)}
              ${more > 0 ? html`<li class="facts-more" part="facts-more">${t('questions.facts.more', { n: more })}</li>` : nothing}
            </ul>`
          : nothing;
      })()}
      <p class="basis">${t('questions.answer.basis')}</p>
    </div>
  </div>`;
}

/** "Working… checking the order", like the chat; the plain line when the card names no record. */
function workingText(w: CardWords, c: Change): string {
  const r = c.records[0];
  return r ? w.t('chat.working.entity', { entity: entityWords(r.entity, r.entityLabel).toLowerCase() }) : w.t('questions.working');
}

function stateLine(w: CardWords, c: Change, q: QuestionTurn): TemplateResult | typeof nothing {
  const { t } = w;
  switch (q.answerState) {
    case 'answering':
      return html`<p class="working" part="question-working" role="status">${workingText(w, c)}</p>`;
    case 'failed':
      return html`<p class="q-state" data-state="failed">${t('questions.failed')}</p>`;
    case 'interrupted':
      return html`<p class="q-state" data-state="interrupted">${t('questions.interrupted')}</p>`;
    case 'hidden-for-you':
      return html`<p class="q-state" data-state="hidden-for-you" part="question-hidden">${t('questions.hidden', { who: q.askedByName })}</p>`;
    default:
      return q.answer ? answerBlock(w, q) : nothing;
  }
}

function turn(w: CardWords, c: Change, q: QuestionTurn): TemplateResult {
  const { t } = w;
  const was = q.statusAtAsk !== c.status ? capital(statusLabel(t, q.statusAtAsk)) : null;
  return html`<li class="q-turn" part="question" data-id=${q.id} data-state=${q.answerState}>
    <p class="q-meta">${t('questions.asked', { who: q.askedByName })} · <time datetime=${q.askedAt} title=${q.askedAt}>${whenWords(t, q.askedAt)}</time></p>
    <p class="q-text">${q.text}</p>
    ${was ? html`<p class="q-meta">${t('questions.at-status', { status: was })}</p>` : nothing}
    ${stateLine(w, c, q)}
  </li>`;
}

/**
 * The thread, as the card's last block: a line that opens it ("Questions (2) ▸", or "Ask the assistant about this ▸" with
 * none), then the turns and the box. Nothing at all unless this person may ask, or there is a thread to read.
 */
export function questionsSection(w: CardWords, c: Change, th: QuestionThread, opts: { meta: boolean; offline: boolean; readOnly: boolean }): TemplateResult | typeof nothing {
  const { t } = w;
  if (!opts.meta || (!c.canAsk && c.questionCount === 0 && th.turns.length === 0)) return nothing;
  const label = c.questionCount > 0 ? t('questions.count', { n: c.questionCount }) : t('questions.ask');
  const decided = c.status !== 'waiting' && c.status !== 'proposed';
  const out = th.outgoing;
  return html`<section class="questions" part="questions" aria-label=${t('questions.label')}>
    <button type="button" class="q-toggle" part="questions-toggle" aria-expanded=${th.open ? 'true' : 'false'} aria-controls=${th.open ? 'q-body' : nothing} @click=${() => th.toggle()}>
      ${label} <span aria-hidden="true">${th.open ? '▾' : '▸'}</span>
    </button>
    ${th.open
      ? html`<div id="q-body" class="q-body">
          ${th.loading ? html`<p class="q-meta" role="status">${t('questions.loading')}</p>` : nothing}
          ${th.loadError ? html`<p class="q-error" role="alert">${th.loadError}</p>` : nothing}
          <ol class="q-thread" aria-live="polite">
            ${th.turns.map((q) => turn(w, c, q))}
            ${out && !out.error
              ? html`<li class="q-turn" data-state="sending">
                  <p class="q-meta">${t('questions.sending')}</p>
                  <p class="q-text">${out.text}</p>
                  <p class="working" part="question-working" role="status">${workingText(w, c)}</p>
                </li>`
              : nothing}
          </ol>
          ${c.canAsk && !opts.readOnly
            ? th.box(w, opts.offline)
            : html`<p class="q-meta" part="questions-closed">${decided ? t('questions.closed') : t('questions.limit-reached')}</p>`}
        </div>`
      : nothing}
  </section>`;
}

/** In the compact card (chat, assistant): only a link that opens the card in the Inbox, where the thread is. */
export function askLink(w: CardWords, c: Change, meta: boolean): TemplateResult | typeof nothing {
  if (!meta || !c.canAsk) return nothing;
  // In the compact card's one action row, a quiet link-button before "More details".
  return html`<button type="button" class="btn quiet" part="ask-link" @click=${() => w.openChange(c.id)}>${w.t('questions.link')} ↗</button>`;
}
