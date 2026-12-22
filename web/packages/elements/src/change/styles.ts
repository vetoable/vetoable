// The card's CSS on the --vt-* tokens (visual spec v2 §4, "Change card", direction A): a surface with radius 18 and a
// soft shadow; the header is a section label with the stage icon, a serif title and a muted line of who asked; "why you"
// in a soft block; effects as a short paragraph; Approve (the accent) and Reject (red words) with their keys where
// there is a keyboard. The diff and the phone layout are in ./diff-styles.ts.
import { css } from 'lit';

export const cardStyles = css`
  .card {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .card:focus {
    outline: none;
  }
  .card:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  .head {
    padding: 22px 26px 12px;
  }
  .head .eyebrow {
    display: flex;
    align-items: center;
    gap: 8px;
    margin: 0;
  }
  .title {
    margin: 8px 0 4px;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
    overflow-wrap: anywhere;
  }
  .why-line {
    margin: 4px 0 8px;
    font-size: var(--_md);
  }
  .why-line.hint {
    font-size: var(--_sm);
    font-style: italic;
    color: var(--_muted);
  }
  .meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 8px;
    align-items: center;
    margin-top: 4px;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .meta b {
    color: var(--_ink);
    font-weight: 600;
  }
  .meta .spark {
    color: var(--_ai);
  }
  .compact-body > summary {
    cursor: pointer;
    min-height: var(--_tap);
    display: flex;
    align-items: center;
    padding: 0 26px;
    font-size: var(--_sm);
    font-weight: 600;
    color: var(--_accent);
  }
  .compact-line {
    margin: 4px 0 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  /* Where it stands, in a sentence (the staff chat): sans, the tone of the status. */
  .status-line {
    margin: 8px 0 0;
    font-size: var(--_md);
    color: var(--_ink);
  }
  .status-line[data-tone='ok'] {
    color: var(--_add-ink, var(--_ink));
  }
  .status-line[data-tone='no'] {
    color: var(--_danger);
  }
  .status-line[data-tone='warn'] {
    color: var(--_warn-ink);
  }
  .agent-work {
    display: flex;
    flex-wrap: wrap;
    gap: 2px 12px;
    align-items: baseline;
    margin: 4px 0 0;
    font-size: var(--_sm);
  }
  .why {
    margin: 12px 0 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    background: var(--_soft);
    font-size: var(--_md);
  }
  .note {
    margin: 12px 26px 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    font-size: var(--_md);
  }
  .note.warn {
    background: var(--_warn-bg);
    color: var(--_warn-ink);
  }
  /* The record's key, quiet: two records may share a name (product map §3). */
  .key {
    font-size: 0.7em;
    font-weight: 400;
    color: var(--_muted);
    font-family: var(--_mono);
  }
  /* Where it stands, once, by the buttons. */
  .card > .status-line {
    margin: 18px 26px 0;
    font-size: var(--_md);
    color: var(--_muted);
    line-height: 1.5;
  }
  /* One sentence by the buttons: its first words are the status, bold, not a second chip. */
  .card > .status-line .pill {
    margin: 0;
    padding: 0;
    border: 0;
    background: none;
    font-size: inherit;
    font-weight: 600;
  }
  .card > .status-line .pill svg {
    display: none;
  }
  .meta .when {
    white-space: nowrap;
  }
  /* The compact card's Withdraw: a quiet link-button, not a full-width button. */
  .btn.quiet {
    width: auto;
    flex: none;
    border-color: transparent;
    background: transparent;
    color: var(--_muted);
    font-weight: 500;
    text-decoration: underline;
    text-underline-offset: 3px;
  }
  .btn.quiet:hover {
    color: var(--_ink);
  }
  .diff-line {
    margin: 6px 0 0;
    font-family: var(--_mono);
    font-size: var(--_sm);
  }
  .diff-line .fld {
    font-family: var(--vt-font, inherit);
    color: var(--_muted);
  }
  .diff-line .was {
    color: var(--_muted);
    text-decoration: line-through;
  }
  .diff-line .is {
    color: var(--_add-ink);
  }
  details.more {
    margin: 14px 26px 18px;
  }
  details.more > summary,
  .compact-body > summary {
    cursor: pointer;
    color: var(--_muted);
    font-size: var(--_sm);
  }
  .more .codes {
    margin: 8px 0 0;
    font-size: var(--_sm);
  }
  .more .codes code {
    font-family: var(--_mono);
    font-size: var(--_xs);
  }
  .steps-here {
    display: block;
    margin: 10px 0 0;
  }
  .head .note.same {
    margin: 10px 0 0;
  }
  .note.same .linkish {
    color: inherit;
    font: inherit;
    text-decoration: underline;
  }
  .sub {
    margin: 0;
    padding: 22px 26px 8px;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--_muted);
  }
  .hidden-note {
    margin: 8px 26px 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .effects ul,
  .decisions {
    list-style: none;
    margin: 0;
    padding: 0 26px 8px;
  }
  .effects li {
    padding: 4px 0;
    font-size: var(--_md);
  }
  .effects .kind {
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--_muted);
    margin-right: 4px;
  }
  .effects[data-sent='no'] li {
    color: var(--_muted);
    text-decoration: line-through;
    text-decoration-thickness: 1px;
  }
  .reason {
    margin: 12px 26px 0;
    font-weight: 600;
  }
  .reason[data-status='rejected'],
  .reason[data-status='failed'] {
    color: var(--_danger);
  }
  .reason[data-status='stale'] {
    color: var(--_warn);
  }
  .approvals {
    margin-top: 12px;
    border-top: 1px solid var(--_line);
    padding-top: 8px;
  }
  .progress {
    margin: 0;
    padding: 4px 26px 4px;
    font-size: var(--_sm);
  }
  .progress .label {
    font-weight: 600;
  }
  .decisions li {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 8px;
    align-items: baseline;
    padding: 4px 0;
    font-size: var(--_sm);
  }
  .ok {
    color: var(--_add);
    font-weight: 600;
  }
  .no {
    color: var(--_danger);
    font-weight: 600;
  }
  .why-not {
    flex-basis: 100%;
    margin-left: 22px;
    color: var(--_muted);
  }
  .nothing-yet {
    margin: 0;
    padding: 8px 26px 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .actions {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    padding: 22px 26px;
  }
  .reject-form {
    display: grid;
    gap: 8px;
    padding: 16px 26px 0;
  }
  .reject-form label,
  .reject-form p {
    margin: 0;
    font-size: var(--_sm);
    font-weight: 600;
  }
  .reject-form input {
    min-height: var(--_tap);
    padding: 0 12px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius);
    background: var(--_bg);
    color: var(--_ink);
  }
  .reject-form input:focus-visible {
    border-color: var(--_accent);
  }
  .reject-form .actions {
    padding: 4px 0 8px;
  }
  .alert {
    margin: 0 26px 16px;
    padding: 12px 16px;
    border-radius: var(--_radius);
    border: 1px solid var(--_danger);
    color: var(--_danger);
    font-weight: 600;
  }
  .alert[data-kind='moved'] {
    border-color: var(--_accent);
    color: var(--_ink);
  }
  .empty {
    padding: var(--_space);
    color: var(--_muted);
  }

  .meta .piece,
  .title .glue {
    white-space: nowrap;
  }
  /* The compact card (in the chat, the assistant): padding 12/14/10, radius 14, a 1 px shadow; the title in the voice
     at 1.2; one row of text actions under a thin rule (polish 5-6). */
  :host([compact]) .card {
    padding: 12px 14px 10px;
    border: 1px solid var(--_line);
    border-radius: 14px;
    box-shadow: 0 1px 2px light-dark(rgb(16 18 22 / 0.05), rgb(0 0 0 / 0.4));
  }
  :host([compact]) .head {
    padding: 0;
  }
  :host([compact]) .title {
    font-family: var(--_voice);
    font-size: var(--_title-compact);
    line-height: 1.25;
  }
  :host([compact]) .title .key {
    font-family: var(--vt-font, inherit);
    font-size: var(--_xs);
  }
  :host([compact]) .meta {
    column-gap: 6px;
    row-gap: 0;
    margin-top: 3px;
    font-size: var(--_xs);
  }
  :host([compact]) .meta b {
    color: var(--_ink);
    font-weight: 600;
  }
  :host([compact]) .diff-line {
    margin-top: 8px;
  }
  :host([compact]) .status-line {
    margin-top: 8px;
    font-size: var(--_sm);
  }
  :host([compact]) .actions {
    align-items: center;
    gap: 12px;
    margin-top: 10px;
    padding: 8px 0 0;
    border-top: 1px solid var(--_line);
    font-size: var(--_sm);
  }
  :host([compact]) .actions .sp {
    flex: 1;
  }
  :host([compact]) .actions .btn.quiet,
  :host([compact]) .more-toggle {
    min-height: 24px;
    padding: 4px 0;
    border: 0;
    background: none;
    color: var(--_ink);
    font: inherit;
    text-decoration: underline;
    text-decoration-color: var(--_line);
    text-underline-offset: 3px;
    cursor: pointer;
  }
  :host([compact]) .more-toggle {
    margin-left: auto; /* at the right of the one row; it wraps only on a phone */
    font-size: var(--_xs);
    color: var(--_muted);
    text-decoration: none;
    white-space: nowrap;
  }
  :host([compact]) .actions .btn.quiet:hover,
  :host([compact]) .more-toggle:hover {
    color: var(--_ink);
    text-decoration-color: var(--_ink);
  }
  :host([compact]) .compact-body {
    margin: 8px -14px 0;
  }
`;

export { diffStyles } from './diff-styles.js';
