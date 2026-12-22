// A run's steps as people read them (design §2 window 6): what the person wrote, what the assistant asked a tool and
// "exactly what the assistant got back" (folded; laid out for reading with every value as sent, the exact bytes one fold
// below - the point of the window is that nothing is retold), what was refused, and each change it asked for, opening its
// card. Arguments and results are both laid out by ../readable.ts.
import { html, nothing, type TemplateResult } from 'lit';
import { recordKeyParts, type AgentRunStep, type AgentRunSummary, type Change } from '@vetoable/client';
import type { Words } from '../change/describe.js';
import { titleOf } from '../change/describe.js';
import { statusPill } from '../change/parts.js';
import { lookupChip, outcomeOf, stageIcon, time } from '../shared.js';
import { readable } from '../readable.js';

export { readable };

/** "agent:assistant" → "assistant". */
export function agentName(agent: string): string {
  return agent.replace(/^agent:/i, '');
}

/** A change the run asked for: loading, not this person's to see, or the change itself. */
export type Proposal = Change | 'loading' | 'hidden';

export interface StepContext {
  w: Words;
  run: AgentRunSummary;
  proposal: (id: string) => Proposal;
  open: (changeId: string) => void;
}

/** "Sam Ortiz" -> "SO". */
export function initials(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean);
  return ((parts[0]?.[0] ?? '') + (parts.length > 1 ? parts[parts.length - 1]![0] : '')).toUpperCase() || '?';
}

/** One row of the timeline: a person's message, the AI's, a run of lookups, a refusal, a proposal, or a notice. */
export type Item =
  | { kind: 'person' | 'ai'; step: AgentRunStep; first: boolean }
  | { kind: 'lookups'; calls: { call: AgentRunStep | null; result: AgentRunStep | null; refused: boolean }[]; at: string | null }
  | { kind: 'refused' | 'proposed' | 'notice'; step: AgentRunStep };

/**
 * The steps as the timeline shows them (spec §4): consecutive tool steps become one group, each call paired with the
 * answer of the same tool that follows it; the AI's name is shown once per series of its messages.
 */
export function timeline(steps: AgentRunStep[]): Item[] {
  const out: Item[] = [];
  for (const s of steps) {
    const last = out[out.length - 1];
    if (s.kind === 'call' || s.kind === 'result') {
      const group = last?.kind === 'lookups' ? last : null;
      const g = group ?? { kind: 'lookups' as const, calls: [], at: s.at };
      if (!group) out.push(g);
      const open = g.calls[g.calls.length - 1];
      if (s.kind === 'result' && open && open.result === null && (open.call?.name ?? null) === (s.name ?? null)) open.result = s;
      else g.calls.push(s.kind === 'call' ? { call: s, result: null, refused: false } : { call: null, result: s, refused: false });
    } else if (s.kind === 'message') {
      const kind = s.role === 'user' ? 'person' : 'ai';
      out.push({ kind, step: s, first: !(last && (last.kind === 'person' || last.kind === 'ai') && last.kind === kind) });
    } else if (s.kind === 'refused' || s.kind === 'proposed') {
      // A refusal is the answer of the call before it: that call's chip shows it refused (rehearsal 14.12), and the line
      // after the lookups says why.
      const open = last?.kind === 'lookups' ? last.calls[last.calls.length - 1] : undefined;
      if (s.kind === 'refused' && open && open.result === null && (open.call?.name ?? null) === (s.name ?? null)) {
        open.result = s;
        open.refused = true;
      }
      out.push({ kind: s.kind === 'refused' ? 'refused' : 'proposed', step: s });
    }
    else out.push({ kind: 'notice', step: s });
  }
  return out;
}

function proposed(x: StepContext, id: string): TemplateResult {
  const { w } = x;
  const p = x.proposal(id);
  if (p === 'hidden') return html`<span class="muted">${w.t('run.proposed.hidden')}</span>`;
  if (p === 'loading') return html`<span class="muted">${w.t('run.proposed.loading')}</span>`;
  return html`<button type="button" class="linkish change-title" part="run-change" @click=${() => x.open(id)}>${titleOf(w, p, recordKeyParts)}</button>
    ${statusPill(w.t, p)}`;
}

const SPARK = '✦';

/** One timeline row: the marker column, the content, the time on the right (under the row on a phone). */
export function item(x: StepContext, i: Item): TemplateResult {
  const { w, run } = x;
  switch (i.kind) {
    case 'person': {
      const who = run.actingForName ?? w.t('run.you');
      return html`<li class="step" data-kind="message" data-role="user" part="step step-user">
        <span class="dot person" aria-hidden="true">${initials(who)}</span>
        <div class="body">
          <p class="who"><b>${who}</b> ${time(i.step.at, 'clock')}</p>
          <p class="human"><span class="vh">${w.t('run.wrote', { who })}: </span>${i.step.text ?? ''}</p>
        </div>
      </li>`;
    }
    case 'ai':
      return html`<li class="step" data-kind="message" data-role="assistant" part="step step-assistant" data-first=${i.first ? 'yes' : 'no'}>
        <span class="dot ai" aria-hidden="true">${SPARK}</span>
        <div class="body">
          ${i.first
            ? html`<p class="who"><b>${run.agentName}</b> <span class="ai" role="img" aria-label=${w.t('ai.badge.label')}>${w.t('ai.badge')}</span> ${time(i.step.at, 'clock')}</p>`
            : html`<p class="who vh">${w.t('run.wrote', { who: run.agentName })}</p>`}
          <p class="voice">${i.step.text ?? ''}</p>
        </div>
      </li>`;
    case 'lookups': {
      const n = i.calls.length;
      return html`<li class="step lookups" data-kind="lookups" part="step step-lookups">
        <span class="dot ring" aria-hidden="true"></span>
        <div class="body">
          <p class="who">${w.t(n === 1 ? 'run.lookups.one' : 'run.lookups', { n })} ${time(i.at, 'clock')}</p>
          <div class="chips">
            ${i.calls.map((c) => {
              const s = c.call ?? c.result!;
              return lookupChip(w, { tool: s.name ?? '?', args: c.call?.arguments ?? null, result: c.result?.result ?? null, ok: !c.refused, outcome: c.refused ? null : outcomeOf(w, c.result?.result ?? null), fullStored: c.result?.fullResultStored === true });
            })}
          </div>
        </div>
      </li>`;
    }
    case 'refused':
      return html`<li class="step refused" data-kind="refused" part="step">
        <span class="dot no" aria-hidden="true">✕</span>
        <div class="body">
          <p class="rule">${w.t('run.refused', { text: i.step.text ?? '' })} ${time(i.step.at, 'clock')}</p>
        </div>
      </li>`;
    case 'proposed':
      return html`<li class="step proposed" data-kind="proposed" part="step">
        <span class="dot stage-dot" aria-hidden="true">${stageIcon('propose', 'line')}</span>
        <div class="body">
          <p class="who">${w.t('run.proposed')} ${time(i.step.at, 'clock')}</p>
          <div class="change-line">${i.step.changeSetId ? proposed(x, i.step.changeSetId) : nothing}</div>
        </div>
      </li>`;
    default:
      // notice, and any kind a later server adds: its text, quietly.
      return html`<li class="step notice" data-kind=${i.step.kind} part="step">
        <span class="dot ring" aria-hidden="true"></span>
        <div class="body"><p class="who">${i.step.text ?? i.step.kind} ${time(i.step.at, 'clock')}</p></div>
      </li>`;
  }
}

/** @deprecated one step on its own: kept for hosts' tests; the window draws timeline(). */
export function step(x: StepContext, s: AgentRunStep): TemplateResult {
  return html`${timeline([s]).map((i) => item(x, i))}`;
}

/** "Northwind Assistant for Sam Ortiz" / "Northwind Assistant, on its own" - by name (ADR 0016 §18). */
export function runWho(w: Words, run: AgentRunSummary): string {
  const agent = run.agentName;
  return run.actingForName ? w.t('runs.for', { agent, person: run.actingForName }) : w.t('runs.alone', { agent });
}
