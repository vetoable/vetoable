// The list's CSS on the --vt-* tokens (visual spec v2 §4, Inbox / Your requests): each change a row card - radius 14,
// the soft shadow, padding 16/20 - with its stage icon, a serif title, a muted line of who asked, and the status and
// time on the right; the chosen one has an accent edge. List and card side by side from 760 px of container.
import { css } from 'lit';

export const listStyles = css`
  /* One tag is a whole approvals area: the list and the chosen change side by side on a wide screen (the change stays
     in view while the list scrolls), the list then the change - with Back - on a narrow one. */
  .wrap {
    display: grid;
    gap: var(--_space);
    align-items: start;
    max-width: 1180px;
  }
  .detail {
    display: grid;
    gap: 8px;
    min-width: 0;
  }
  .back {
    display: none;
    justify-self: start;
  }
  @container (min-width: 760px) {
    .wrap.inline {
      /* A list wide enough that a title never breaks inside a word; the card takes the rest. */
      grid-template-columns: minmax(320px, 380px) minmax(0, 1fr);
    }
    .wrap.inline .detail {
      position: sticky;
      top: 16px;
    }
  }
  @container (max-width: 759px) {
    .wrap.inline:not([data-open]) .detail {
      display: none;
    }
    .wrap.inline[data-open] .list {
      display: none;
    }
    .wrap.inline[data-open] .back {
      display: inline-flex;
    }
  }
  /* The rows sit on the page's own tone, so a dark window reads right on any host page. */
  .list {
    display: grid;
    gap: 12px;
    padding: 16px;
    border-radius: var(--_radius-card);
    background: var(--_page);
  }
  .list-head {
    padding: 0 4px;
  }
  .list-title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .count {
    margin: 4px 0 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  ul {
    list-style: none;
    margin: 0;
    padding: 0;
    display: grid;
    gap: 8px;
  }
  .item {
    display: grid;
    grid-template-columns: 22px minmax(0, 1fr) auto;
    gap: 12px;
    align-items: start;
    width: 100%;
    min-height: var(--_tap);
    padding: 16px 20px;
    border: 1px solid transparent;
    border-radius: 14px;
    background: var(--_bg);
    box-shadow: var(--_shadow);
    color: inherit;
    text-align: left;
    cursor: pointer;
  }
  .item:hover {
    border-color: var(--_line);
  }
  .item[aria-current='true'] {
    border-color: var(--_accent);
  }
  .item:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  .item-stage {
    padding-top: 4px;
    color: var(--_accent);
  }
  .item-main {
    display: grid;
    gap: 4px;
    min-width: 0;
  }
  .item-title .glue {
    white-space: nowrap;
  }
  .item-title .key {
    font-size: 0.75em;
    font-weight: 400;
    color: var(--_muted);
    font-family: var(--_mono);
  }
  .item-title {
    font-weight: 500;
    font-size: var(--_row);
    line-height: 1.3;
    font-family: var(--_voice);
    /* Never inside a word ("Adventur / er"): lines break between words only. */
    overflow-wrap: normal;
    hyphens: manual;
  }
  .item-summary {
    font-size: var(--_sm);
    overflow-wrap: normal;
    hyphens: manual;
  }
  /* Each row measures itself: a narrow one puts its status under the title instead of squeezing it. */
  ul > li {
    container-type: inline-size;
  }
  .item-meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 12px;
    align-items: center;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .spark {
    color: var(--_ai);
  }
  .item-side {
    display: grid;
    justify-items: end;
    gap: 4px;
  }
  .empty,
  .pick {
    margin: 0;
    padding: var(--_space);
    color: var(--_muted);
  }
  .pick {
    border: 1px dashed var(--_line);
    border-radius: var(--_radius);
  }
  .more {
    padding: 4px 0;
  }
  .alert {
    margin: 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    border: 1px solid var(--_danger);
    color: var(--_danger);
    font-weight: 600;
  }
  @container (max-width: 520px) {
    .item {
      grid-template-columns: 22px minmax(0, 1fr);
      padding: 16px;
    }
    .item-side {
      grid-column: 2;
      display: flex;
      justify-items: start;
      gap: 8px;
      align-items: center;
    }
  }
`;
