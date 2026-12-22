// <vetoable-agents>' CSS on the --vt-* tokens (visual spec v2 §4, Agents): a card (A) with a serif title; "Can ask for"
// lists actions in the serif voice with a "needs 2" pill; what it reads in the interface font with sensitive fields in
// --vt-warn; what it does not see and why, muted; the tools' answers as lookup chips. Profiles beside the view from
// 820 px of container, stacked below.
import { css } from 'lit';

export const agentsStyles = css`
  .agents {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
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
  .body {
    display: grid;
    gap: 0;
  }
  @container (min-width: 820px) {
    .body.admin {
      grid-template-columns: minmax(240px, 1fr) 2fr;
    }
    .body.admin .profiles {
      border-right: 1px solid var(--_line);
      border-bottom: 0;
    }
  }
  .profiles {
    padding: 0 0 16px;
    border-bottom: 1px solid var(--_line);
  }
  .profiles ul {
    list-style: none;
    margin: 0;
    padding: 0 12px;
    display: grid;
    gap: 4px;
  }
  .profile {
    display: grid;
    gap: 4px;
    width: 100%;
    min-height: var(--_tap);
    padding: 12px 16px;
    border: 1px solid transparent;
    border-radius: var(--_radius);
    background: transparent;
    color: inherit;
    text-align: left;
    cursor: pointer;
  }
  .profile:hover {
    background: var(--_soft);
  }
  .profile[aria-current='true'] {
    border-color: var(--_accent);
  }
  .profile .name {
    font-weight: 500;
    font-size: var(--_row);
    line-height: 1.3;
    font-family: var(--_voice);
  }
  .profile .tag {
    justify-self: start;
  }
  .for {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    align-items: end;
    padding: 12px 26px 0;
  }
  .for label {
    display: grid;
    gap: 4px;
    flex: 1 1 10em;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--_muted);
  }
  .for input {
    min-height: var(--_tap);
    padding: 0 12px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius);
    background: var(--_bg);
    color: var(--_ink);
    font-size: var(--_md);
    text-transform: none;
    letter-spacing: normal;
    min-width: 0;
  }
  .fingerprint {
    margin: 4px 0 0;
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
  }
  .part {
    padding: 0 26px 8px;
  }
  .sub {
    margin: 0;
    padding: 16px 26px 8px;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--_muted);
  }
  .part .sub {
    padding-left: 0;
    padding-right: 0;
  }
  .plain,
  .entities,
  .fields {
    list-style: none;
    margin: 0;
    padding: 0;
  }
  .plain li,
  .entities > li {
    padding: 4px 0;
    overflow-wrap: anywhere;
  }
  .action-label {
    font-weight: 400;
    font-size: var(--_md);
    line-height: 1.55;
    font-family: var(--_voice);
  }
  .fields {
    padding-left: 16px;
  }
  .fields li {
    display: flex;
    flex-wrap: wrap;
    gap: 2px 8px;
    align-items: baseline;
    padding: 2px 0;
    font-size: var(--_sm);
  }
  .desc,
  .links {
    margin: 2px 0;
    font-size: var(--_sm);
  }
  .code-name {
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    overflow-wrap: anywhere;
  }
  .tag {
    display: inline-flex;
    padding: 2px 6px;
    border-radius: var(--_radius-code);
    border: 1px solid var(--_line);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.2;
    color: var(--_muted);
  }
  .tag.need {
    color: var(--_accent);
    border-color: color-mix(in srgb, var(--_accent) 35%, var(--_line));
  }
  .tag.warn {
    border-color: color-mix(in srgb, var(--_warn) 35%, var(--_line));
    color: var(--_warn);
  }
  .tag.warn .mask {
    font-family: var(--_mono);
  }
  .not-visible li {
    color: var(--_muted);
    font-size: var(--_sm);
  }
  .not-visible b {
    color: var(--_ink);
  }
  .part p {
    margin: 2px 0;
    font-size: var(--_sm);
  }
  .chips {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .empty {
    margin: 0;
    padding: var(--_space);
    color: var(--_muted);
  }
  .alert {
    margin: 16px 26px;
    color: var(--_danger);
    font-weight: 600;
  }
  @container (max-width: 520px) {
    .head {
      padding: 16px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .part,
    .sub {
      padding-left: 16px;
      padding-right: 16px;
    }
    .for {
      padding: 12px 16px 0;
    }
    .alert {
      margin: 16px;
    }
  }
`;
