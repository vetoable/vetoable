// <vetoable-settings>'s CSS on the --vt-* tokens: a card with a serif title like the other Admin windows, "Needs attention"
// on top, a filter box, and each group a <details> that folds. No inline style (the console sends a strict style-src);
// light and dark come from the tokens; on a phone a setting's label sits above its value.
import { css } from 'lit';

export const settingsStyles = css`
  .settings {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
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
  .intro,
  .about {
    margin: 6px 0 0;
    font-size: var(--_sm);
    color: var(--_muted);
    max-width: 62em;
  }
  .attention {
    margin: 12px 26px 4px;
    padding: 14px 16px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius);
    background: var(--_soft);
  }
  .attention.has-warning {
    border-color: color-mix(in srgb, var(--_warn) 45%, var(--_line));
    background: var(--_warn-bg);
  }
  .attention-title {
    margin: 0 0 8px;
    font-weight: 600;
  }
  .attention ul {
    margin: 0;
    padding: 0;
    list-style: none;
    display: grid;
    gap: 8px;
  }
  .attention li {
    display: grid;
    grid-template-columns: 5.5em minmax(0, 1fr);
    gap: 4px 12px;
    font-size: var(--_sm);
    overflow-wrap: anywhere;
  }
  .kind {
    font-size: var(--_xs);
    font-weight: 600;
    color: var(--_muted);
  }
  .kind[data-kind='warning'] {
    color: var(--_warn-ink);
  }
  .quiet {
    margin: 0;
    color: var(--_muted);
    font-size: var(--_sm);
  }
  .find {
    display: flex;
    flex-wrap: wrap;
    gap: 8px 14px;
    align-items: center;
    padding: 14px 26px;
  }
  .find label {
    font-size: var(--_sm);
    font-weight: 600;
  }
  .find input {
    flex: 1 1 14em;
    min-width: 0;
    max-width: 28em;
    min-height: var(--_tap);
    box-sizing: border-box;
    padding: 0 12px;
    font: inherit;
    color: var(--_ink);
    background: var(--_bg);
    border: 1px solid var(--_muted);
    border-radius: var(--_radius-code);
  }
  .find input:focus-visible,
  summary:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  .count {
    font-size: var(--_sm);
    color: var(--_muted);
  }
  details {
    border-top: 1px solid var(--_line);
  }
  summary {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 12px;
    align-items: baseline;
    min-height: var(--_tap);
    box-sizing: border-box;
    padding: 12px 26px;
    cursor: pointer;
    list-style: none;
  }
  summary::-webkit-details-marker {
    display: none;
  }
  summary::before {
    content: '▸';
    color: var(--_muted);
    width: 1em;
  }
  details[open] > summary::before {
    content: '▾';
  }
  summary:hover {
    background: var(--_soft);
  }
  .group-title {
    font-weight: 600;
    font-family: var(--_voice);
    font-size: var(--_voice-size);
  }
  .group-count {
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .body {
    padding: 0 26px 18px;
  }
  .about {
    margin: 0 0 10px;
  }
  .section-title {
    margin: 18px 0 2px;
    font-weight: 600;
    font-size: var(--_sm);
  }
  dl {
    margin: 0;
  }
  .item {
    display: grid;
    grid-template-columns: minmax(0, 5fr) minmax(0, 7fr);
    gap: 4px 20px;
    padding: 10px 0;
    border-top: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    font-size: var(--_sm);
  }
  dl > .item:first-child {
    border-top: 0;
  }
  dt {
    color: var(--_muted);
    overflow-wrap: anywhere;
  }
  dd {
    margin: 0;
    min-width: 0;
    overflow-wrap: anywhere;
  }
  .value {
    display: block;
    color: var(--_ink);
  }
  .values {
    margin: 4px 0 0;
    padding: 0;
    list-style: none;
    display: flex;
    flex-wrap: wrap;
    gap: 4px 6px;
  }
  .values li {
    padding: 1px 8px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius-code);
    background: var(--_soft);
    font-size: var(--_xs);
  }
  .values li.more {
    border-color: transparent;
    background: none;
    color: var(--_muted);
  }
  .meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 10px;
    margin-top: 4px;
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .protects {
    padding: 0 6px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius-code);
    color: var(--_muted);
    white-space: nowrap;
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
  @container (max-width: 520px) {
    .head,
    .find,
    summary {
      padding-left: 14px;
      padding-right: 14px;
    }
    .attention {
      margin-left: 14px;
      margin-right: 14px;
    }
    .body {
      padding: 0 14px 14px;
    }
    .item,
    .attention li {
      grid-template-columns: minmax(0, 1fr);
    }
  }
`;
