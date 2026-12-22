// The diff's CSS (visual spec v2 §4): a table in the mono token, its headers xs upper case, the field's name in the
// interface font, the old value muted and struck, the new one in --vt-add, "now" as a warn pill; red only for the
// values of a record the change deletes. On a phone (≤ 520 px) the diff stacks per record - "Refunded: ~~$0.00~~ →
// $49.90" - and the card's paddings and buttons follow (full width, the main one first, at least 44 px).
import { css } from 'lit';

export const diffStyles = css`
  .scroll {
    overflow-x: auto;
    padding: 0 26px;
  }
  .diff {
    width: 100%;
    border-collapse: collapse;
    font-size: var(--_sm);
    line-height: 1.5;
  }
  .diff thead th {
    text-align: left;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--_muted);
    padding: 8px 12px 8px 0;
    border-bottom: 1px solid var(--_line);
  }
  .diff td,
  .diff th.fld {
    padding: 8px 12px 8px 0;
    border-bottom: 1px solid var(--_line);
    text-align: left;
    vertical-align: top;
  }
  .diff th.fld {
    font-weight: 400;
    font-size: var(--_sm);
    line-height: 1.5;
  }
  .diff td {
    white-space: nowrap;
    font-family: var(--_mono);
  }
  .diff td.long {
    white-space: normal;
    min-width: 14em;
  }
  .diff .rowhead th {
    font-weight: 600;
    font-size: var(--_sm);
    line-height: 1.5;
    text-align: left;
    padding: 12px 0 4px;
    border-bottom: 1px solid var(--_line);
  }
  /* The old value of a changed field is neutral - muted and struck - and the new one is highlighted. Red is only for
     values that go away: a record the change deletes (QA pass 6 P21). */
  .diff .was {
    color: var(--_muted);
    text-decoration: line-through;
    text-decoration-thickness: 1px;
  }
  .diff tbody[data-kind='deleted'] .was {
    color: var(--_danger);
  }
  .diff .is {
    color: var(--_add);
  }
  .diff .none {
    color: var(--_muted);
    text-decoration: none;
  }
  .diff .hidden {
    color: var(--_warn);
    letter-spacing: 0.08em;
  }
  .now-value {
    display: inline-flex;
    margin: 4px 0 0;
    padding: 4px 7px;
    border-radius: var(--_radius-code);
    border: 1px solid color-mix(in srgb, var(--_warn) 35%, var(--_line));
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
    color: var(--_warn);
    text-decoration: none;
  }
  .diff td .now-value {
    display: flex;
    width: fit-content;
  }
  .ref {
    font-size: var(--_xs);
    line-height: 1.4;
    margin-left: 4px;
  }
  @container (max-width: 520px) {
    .head {
      padding: 16px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .scroll {
      padding: 0 16px;
    }
    .diff thead {
      position: absolute;
      width: 1px;
      height: 1px;
      overflow: hidden;
      clip-path: inset(50%);
    }
    .diff,
    .diff tbody,
    .diff tr {
      display: block;
    }
    .diff tbody.rec {
      margin: 8px 0;
    }
    .diff .rowhead th {
      display: block;
    }
    .diff tr:not(.rowhead) {
      display: flex;
      flex-wrap: wrap;
      align-items: baseline;
      gap: 4px 8px;
      padding: 8px 0;
      border-bottom: 1px solid var(--_line);
    }
    .diff tr:not(.rowhead) th.fld {
      padding: 0;
      border: 0;
    }
    .diff tr:not(.rowhead) th.fld::after {
      content: ':';
    }
    .diff td,
    .diff td.long {
      padding: 0;
      border: 0;
      white-space: normal;
      min-width: 0;
      overflow-wrap: anywhere;
    }
    .diff td.is::before {
      content: '→ ';
      color: var(--_muted);
    }
    .sub,
    .progress,
    .nothing-yet,
    .actions,
    .reject-form,
    .effects ul,
    .decisions {
      padding-left: 16px;
      padding-right: 16px;
    }
    .note,
    .reason,
    .hidden-note,
    .alert {
      margin-left: 16px;
      margin-right: 16px;
    }
    .compact-body > summary {
      padding: 0 16px;
    }
    .actions {
      flex-direction: column;
    }
    .actions .btn {
      width: 100%;
    }
    /* A quiet action (the compact card's Withdraw) stays a link-button: its own width, at the start. */
    .actions .btn.quiet {
      width: auto;
      align-self: flex-start;
    }
    /* The compact card keeps its one action row (polish 6), narrow or not. */
    :host([compact]) .actions {
      flex-direction: row;
      flex-wrap: wrap;
      row-gap: 2px;
    }
  }
`;
