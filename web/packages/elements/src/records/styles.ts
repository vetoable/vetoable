// The record history's CSS on the --vt-* tokens (the diff and the journal bring their own).
import { css } from 'lit';

export const historyStyles = css`
  .history {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .list-head {
    padding: 22px 26px 8px;
  }
  .list-title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .entries {
    list-style: none;
    margin: 0;
    padding: 0;
  }
  .entry {
    padding: 16px 26px;
  }
  .entry + .entry {
    border-top: 1px solid var(--_line);
  }
  .entry-head {
    display: grid;
    gap: 4px;
  }
  .entry-head .title {
    font-weight: 500;
    font-size: var(--_row);
    line-height: 1.3;
    font-family: var(--_voice);
    text-decoration: none;
  }
  .meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 8px;
    align-items: center;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .meta b {
    color: var(--_ink);
  }
  details {
    margin: 8px 0;
  }
  summary {
    cursor: pointer;
    font-size: var(--_sm);
    font-weight: 600;
    color: var(--_accent);
    min-height: 32px;
    display: list-item;
  }
  details .scroll {
    margin-top: 8px;
    padding: 0;
  }
  .journal-head {
    margin: 12px 0 4px;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--_muted);
  }
  .actions {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    padding: 8px 0 0;
  }
  .empty {
    margin: 0;
    padding: var(--_space);
    color: var(--_muted);
  }
  .alert {
    margin: 8px 0;
    color: var(--_danger);
    font-weight: 600;
  }
  .more {
    padding: 12px 26px 22px;
  }
  @container (max-width: 520px) {
    .list-head {
      padding: 16px 16px 8px;
    }
    .list-title {
      font-size: var(--_lg-phone);
    }
    .entry {
      padding: 16px;
    }
    .more {
      padding: 12px 16px 16px;
    }
  }
`;
