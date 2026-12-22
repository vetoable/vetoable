// The run windows' CSS on the --vt-* tokens (visual spec v2 §4, "Agent run"): a card with a serif title, and a
// timeline - a 28px marker column with a thin line between markers, people in a soft block, the AI in the serif voice
// with no block, lookups as chips under one ring, a refusal in red words, a proposal with its stage icon. The list
// shares the changes list's look (its styles are reused).
import { css } from 'lit';
import { listStyles } from '../changes/styles.js';

export const runStyles = css`
  .run {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
    padding: 22px 26px 12px;
  }
  .head .eyebrow {
    margin: 0;
  }
  .title {
    margin: 8px 0 4px;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 0;
    margin: 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .meta span + span::before {
    content: ' · ';
    white-space: pre;
  }
  .tl {
    list-style: none;
    margin: 0;
    padding: 4px 26px 26px;
  }
  .step {
    display: grid;
    grid-template-columns: 28px minmax(0, 1fr);
    gap: 12px;
    padding: 12px 0;
    position: relative;
  }
  .step:not(:last-child)::after {
    content: '';
    position: absolute;
    left: 13px;
    top: 40px;
    bottom: -12px;
    width: 1px;
    background: var(--_line);
  }
  .dot {
    width: 28px;
    height: 28px;
    border-radius: 50%;
    display: grid;
    place-items: center;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
  }
  .dot.person {
    background: var(--_soft);
    color: var(--_ink);
  }
  .dot.ai {
    background: var(--_voice-bg);
    color: var(--_ai);
  }
  .dot.ring {
    width: 20px;
    height: 20px;
    margin: 4px;
    border: 1px solid var(--_line);
    background: var(--_bg);
  }
  .dot.no {
    background: color-mix(in srgb, var(--_danger) 14%, transparent);
    color: var(--_danger);
  }
  .dot.stage-dot {
    background: none;
  }
  .body {
    min-width: 0;
  }
  .who {
    display: flex;
    flex-wrap: wrap;
    align-items: baseline;
    gap: 4px 8px;
    margin: 4px 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .who b {
    color: var(--_ink);
    font-weight: 600;
  }
  .who .time,
  .rule .time {
    margin-left: auto;
  }
  .human {
    margin: 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    background: var(--_soft);
    white-space: pre-wrap;
    overflow-wrap: anywhere;
  }
  .voice {
    margin: 0;
    font-weight: 400;
    font-size: var(--_voice-size);
    line-height: 1.6;
    font-family: var(--_voice);
    white-space: pre-wrap;
    overflow-wrap: anywhere;
  }
  .step[data-first='no'] {
    padding-top: 0;
  }
  .step[data-first='no'] .dot {
    visibility: hidden;
  }
  .chips {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .rule {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 8px;
    margin: 4px 0;
    font-weight: 600;
    color: var(--_danger);
  }
  .rule .time {
    font-weight: 400;
  }
  .change-line {
    display: flex;
    flex-wrap: wrap;
    gap: 8px 12px;
    align-items: center;
  }
  .change-title {
    font-weight: 600;
    text-decoration: none;
  }
  .empty {
    margin: 0;
    padding: var(--_space);
    color: var(--_muted);
  }
  .alert {
    margin: 8px 26px;
    color: var(--_danger);
    font-weight: 600;
  }
  .more {
    padding: 0 26px 26px;
  }
  @container (max-width: 520px) {
    .head {
      padding: 16px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .tl {
      padding: 4px 16px 16px;
    }
    .voice {
      font-size: var(--_voice-phone);
    }
    .who .time,
    .rule .time {
      margin-left: 0;
      flex-basis: 100%;
    }
    .alert {
      margin: 8px 16px;
    }
    .more {
      padding: 0 16px 16px;
    }
  }
`;

export const runsListStyles = [
  listStyles,
  css`
    /* Keep the shared row breakpoint relative to the list even beside an open run. */
    .list {
      container-type: inline-size;
    }
  `,
];
