// <vetoable-review-record>'s CSS on the --vt-* tokens: a card with a serif title like the other Admin windows, a window
// selector, a table with one row per action (a bar from <progress>, never an inline style: the console sends a strict
// style-src), and the reasons under a row as a plain list.
import { css } from 'lit';

export const reviewStyles = css`
  .review {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
    display: flex;
    flex-wrap: wrap;
    gap: 8px 16px;
    align-items: baseline;
    justify-content: space-between;
    padding: 22px 26px 8px;
  }
  .title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .intro {
    margin: 0;
    padding: 0 26px 12px;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  select {
    font: inherit;
    color: var(--_ink);
    background: var(--_bg);
    border: 1px solid var(--_line);
    border-radius: var(--_radius-code);
    padding: 4px 8px;
  }
  .scroll {
    overflow-x: auto;
  }
  table {
    width: 100%;
    border-collapse: collapse;
    font-size: var(--_sm);
  }
  caption {
    position: absolute;
    width: 1px;
    height: 1px;
    overflow: hidden;
    clip-path: inset(50%);
  }
  th,
  td {
    padding: 10px 14px;
    text-align: left;
    vertical-align: top;
    border-top: 1px solid var(--_line);
  }
  th:first-child,
  td:first-child {
    padding-left: 26px;
  }
  th:last-child,
  td:last-child {
    padding-right: 26px;
  }
  thead th {
    border-top: 0;
    font-size: var(--_xs);
    font-weight: 600;
    color: var(--_muted);
  }
  .num {
    font-variant-numeric: tabular-nums;
    white-space: nowrap;
  }
  .action {
    font-weight: 500;
    font-family: var(--_voice);
  }
  .who,
  .muted {
    display: block;
    font-size: var(--_xs);
    color: var(--_muted);
    font-weight: 400;
    font-family: inherit;
  }
  .right {
    display: flex;
    gap: 8px;
    align-items: center;
  }
  progress {
    appearance: none;
    width: 96px;
    height: 8px;
    border: 0;
    border-radius: 4px;
    overflow: hidden;
    background: var(--_line);
    color: var(--_accent);
  }
  progress::-webkit-progress-bar {
    background: var(--_line);
  }
  progress::-webkit-progress-value {
    background: var(--_accent);
  }
  progress::-moz-progress-bar {
    background: var(--_accent);
  }
  .linkish {
    padding: 0;
    border: 0;
    background: none;
    font: inherit;
    font-size: var(--_xs);
    color: var(--_accent);
    cursor: pointer;
    text-decoration: underline;
  }
  .reasons {
    margin: 8px 0 0;
    padding: 0;
    list-style: none;
    display: grid;
    gap: 8px;
    max-width: 52em;
  }
  .reasons .what {
    display: block;
    color: var(--_muted);
    font-size: var(--_xs);
  }
  .reasons .why {
    display: block;
    overflow-wrap: anywhere;
  }
  .empty,
  .alert {
    margin: 0;
    padding: 22px 26px;
    color: var(--_muted);
  }
  .alert {
    color: var(--_danger, var(--_ink));
  }
`;
