// <vetoable-audit>'s CSS on the --vt-* tokens: the search form in a grid that folds to one column on a phone.
import { css } from 'lit';

export const auditStyles = css`
  .audit {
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
    align-items: center;
    justify-content: space-between;
    padding: 22px 26px 12px;
  }
  .title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .tools,
  .buttons {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .search {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(12em, 1fr));
    gap: 12px 16px;
    padding: 4px 26px 16px;
    border-bottom: 1px solid var(--_line);
  }
  .field {
    display: grid;
    gap: 4px;
    font-size: var(--_xs);
    font-weight: 600;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--_muted);
  }
  .field input {
    min-height: var(--_tap);
    padding: 0 12px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius);
    font-size: var(--_md);
    text-transform: none;
    letter-spacing: normal;
    background: var(--_bg);
    color: var(--_ink);
    font: inherit;
    font-weight: 400;
    min-width: 0;
  }
  .buttons {
    grid-column: 1 / -1;
  }
  .out {
    padding: 12px 14px 22px;
  }
  .count {
    margin: 4px 12px 8px;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .note,
  .outcome {
    margin: 8px 12px;
    padding: 12px 16px;
    border-radius: var(--_radius);
    border: 1px solid var(--_line);
    font-size: var(--_sm);
    font-weight: 600;
  }
  .outcome[data-kind='ok'] {
    border-color: var(--_add);
    color: var(--_add);
  }
  .outcome[data-kind='warn'] {
    border-color: var(--_warn);
    color: var(--_warn);
  }
  .outcome[data-kind='bad'] {
    border-color: var(--_danger);
    color: var(--_danger);
  }
  .alert {
    margin: 8px 12px;
    color: var(--_danger);
    font-weight: 600;
  }
  .journal .change {
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    min-height: 0;
  }
  .verify {
    margin: 8px 12px 0;
  }
  .more {
    padding: 12px 12px 0;
  }
  @container (max-width: 520px) {
    .head {
      padding: 16px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .search {
      padding: 4px 16px 16px;
    }
    .out {
      padding: 8px 4px 16px;
    }
  }
`;
