// What an agent sees acting for a person (design §2 window 8), in people's words first and then exactly as its tools
// answer: what it may ask for (and how many approvals), what it reads (sensitive fields reach it as ***), what it does not
// see and why (the server's reason, by code), its profile's ceiling, its tools, and the raw describe_model and
// describe_entity answers laid out for reading with every value as sent (../readable.ts), the exact bytes one fold below.
// Nothing here is written by the window: it shows the server's view.
import { html, nothing, type TemplateResult } from 'lit';
import type { AgentView, ServerText } from '@vetoable/client';
import type { MessageKey } from '../messages.js';
import type { Words } from '../change/describe.js';
import { lookupChip, outcomeOf } from '../shared.js';

export interface ViewWords extends Words {
  server: (t: ServerText) => string;
  level: number;
}

const list = (xs: readonly string[]) => xs.join(', ');

/** "entity" → "data"; a kind a later server adds is shown as it came. */
function kindWord(w: Words, kind: string): string {
  const key = `agents.kind.${kind}` as MessageKey;
  const s = w.t(key);
  return s === key ? kind : s;
}

function section(w: ViewWords, title: MessageKey, body: TemplateResult | typeof nothing): TemplateResult {
  return html`<section class="part">
    <div class="sub" role="heading" aria-level=${w.level + 1}>${w.t(title)}</div>
    ${body}
  </section>`;
}

export function agentView(w: ViewWords, v: AgentView): TemplateResult {
  const { t } = w;
  const agent = v.agent === '*' || v.profile === 'default' ? t('agents.default') : v.agentName;
  return html`<article class="view" part="agent-view" aria-labelledby="vh">
    <header class="head">
      <div id="vh" class="title" part="title" role="heading" aria-level=${w.level}>${t('agents.view.title', { agent, person: v.actingForName })}</div>
      <p class="muted fingerprint">${t('agents.view.fingerprint', { hash: v.modelHash.slice(0, 12) })}</p>
    </header>
    ${section(
      w,
      'agents.can-propose',
      html`<ul class="plain">
        ${v.canPropose.map(
          (a) => html`<li>
            <span class="action-label">${a.label}</span> <span class="muted code-name">${a.action}</span>
            <span class="tag need">${a.approvals === null ? t('agents.approvals.policy') : t(a.approvals === 1 ? 'agents.approvals.one' : 'agents.approvals.many', { n: a.approvals })}</span>
          </li>`,
        )}
      </ul>`,
    )}
    ${section(
      w,
      'agents.entities',
      html`<ul class="entities">
        ${v.entities.map(
          (e) => html`<li part="agent-entity">
            <div><b>${e.name}</b> ${e.readOnly ? html`<span class="tag">${t('agents.entity.read-only')}</span>` : nothing}</div>
            ${e.description ? html`<p class="muted desc">${e.description}</p>` : nothing}
            <ul class="fields">
              ${e.fields.map(
                (f) => html`<li data-sensitive=${f.sensitive ? 'yes' : 'no'}>
                  <span class="code-name">${f.name}</span>
                  ${f.sensitive ? html`<span class="tag warn"><span class="mask" aria-hidden="true">***</span> ${t('agents.field.sensitive')}</span>` : nothing}
                  ${f.readOnly ? html`<span class="tag">${t('agents.field.read-only')}</span>` : nothing}
                  ${f.description ? html`<span class="muted">${f.description}</span>` : nothing}
                </li>`,
              )}
            </ul>
            ${e.links.length > 0 ? html`<p class="muted links">${t('agents.links', { list: list(e.links) })}</p>` : nothing}
          </li>`,
        )}
      </ul>`,
    )}
    ${section(
      w,
      'agents.not-visible',
      v.notVisible.length === 0
        ? html`<p class="muted">${t('agents.not-visible.none')}</p>`
        : html`<ul class="plain not-visible" part="not-visible">
            ${v.notVisible.map(
              (n) => html`<li>
                <b>${n.name}</b> <span class="tag">${kindWord(w, n.kind)}</span>
                — ${w.server(n.reason)}
              </li>`,
            )}
          </ul>`,
    )}
    ${section(
      w,
      'agents.ceiling',
      html`<p>${v.ceiling.actions.length > 0 ? t('agents.may-ask', { list: list(v.ceiling.actions) }) : t('agents.may-ask.none')}</p>
        <p>${v.ceiling.entities === null ? t('agents.reads.all') : t('agents.reads', { list: list(v.ceiling.entities) })}</p>`,
    )}
    ${section(w, 'agents.tools', html`<p class="code-name">${list(v.tools)}</p>`)}
    ${section(
      w,
      'agents.raw',
      html`<div class="chips">
        ${lookupChip(w, { tool: 'describe_model', args: null, result: v.raw.describeModel, ok: true, outcome: null })}
        ${Object.entries(v.raw.describeEntity).map(([entity, text]) =>
          lookupChip(w, { tool: 'describe_entity', args: JSON.stringify({ entity }), result: text, ok: true, outcome: outcomeOf(w, text) }),
        )}
      </div>`,
    )}
  </article>`;
}
