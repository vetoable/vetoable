// One row of the list (visual spec v2 §4, Inbox): the stage icon, the title in the serif row size, what tells it from a
// similar change (the server's summary - never a value of the diff), who asked (through ✦ which assistant),
// and on the right the approvals or the status, and when - relative, its full date as the title (review E4-3).
import { html, nothing, type TemplateResult } from 'lit';
import type { Change } from '@vetoable/client';
import { quietTitle, reasonLine, summaryOf, type Words } from '../change/describe.js';
import { shownStatus, statusPill } from '../change/parts.js';
import { stageIcon, stageOf, time } from '../shared.js';

export function listItem(w: Words, c: Change, current: boolean, choose: () => void): TemplateResult {
  const { t } = w;
  const summary = summaryOf(w, c);
  const stage = stageOf(shownStatus(c));
  return html`<button type="button" class="item" part="item" aria-current=${current ? 'true' : 'false'} @click=${choose}>
    <span class="item-stage">${stage ? stageIcon(stage, 'head') : nothing}</span>
    <span class="item-main">
      <span class="item-title">${quietTitle(w, c)}${c.isTrial ? html` <span class="pill trial" part="trial">${t('badge.trial')}</span>` : nothing}</span>
      ${summary ? reasonLine(summary, 'item-summary', 'item-summary') : nothing}
      <span class="item-meta">
        <span>${c.author.person}${c.author.via
          ? html` ${t('list.via')} <span class="spark" role="img" aria-label=${t('ai.badge.label')}>✦</span> ${c.author.via}`
          : nothing}</span>
        ${c.requiredApprovals > 1 ? html`<span>${t('list.approvals', { given: c.approvals, required: c.requiredApprovals })}</span>` : nothing}
      </span>
    </span>
    <span class="item-side">${statusPill(t, c)} ${time(c.createdAt, true)}</span>
  </button>`;
}
