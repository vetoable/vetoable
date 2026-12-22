// Part renderers only the staff chat registers (design §19): a change the assistant asked for, drawn as the same card in
// its compact form - read with this person's rights, its buttons strictly from can* (U1), its decisions inside the
// person's own click (U10) - and a step as a quiet line (names only, as the server sends it). The customer chat's entry
// never imports this file.
import { html } from 'lit';
import '../change/vetoable-change.js';
import type { PartRenderer } from './parts-safe.js';

export const staffParts: Readonly<Record<string, PartRenderer>> = {
  'change-ref': (p) =>
    p.changeSetId
      ? html`<vetoable-change
          class="ref"
          compact
          heading-level="3"
          change-id=${p.changeSetId}
          exportparts="card,title,status,diff,actions,button,button-primary,agent-work,run-link"
        ></vetoable-change>`
      : html``,
  // A tool step as a chip (spec §4): the tool in the code chip's accent, what it was about beside it.
  step: (p) => html`<span class="step" part="chat-step"><span class="fn">${p.name ?? ''}</span>${p.summary ? html` ${p.summary}` : ''}</span>`,
};
