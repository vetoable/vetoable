// The chat's CSS on the --vt-* tokens, shared by every chat built on the core (visual spec v2 §4, Staff chat): a person's
// messages on the right in a soft block (radius 16, its corner 6), the AI's on the left after its ✦ mark in the serif
// voice with no block, its tool steps as chips under the text, a proposal as the compact card; the box with a line
// border, the accent on focus, Send as the main button. Parts: chat, message, bubble-me, bubble-ai, composer, send,
// status (design §19).
import { css } from 'lit';

export const chatStyles = css`
  .chat {
    display: flex;
    flex-direction: column;
    max-height: var(--vt-chat-height, 640px);
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 16px;
    align-items: baseline;
    justify-content: space-between;
    padding: 16px 22px 12px;
    border-bottom: 1px solid var(--_line);
  }
  .title {
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .links {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 16px;
    font-size: var(--_sm);
  }
  .lane {
    list-style: none;
    margin: 0;
    padding: 22px;
    display: flex;
    flex-direction: column;
    gap: 16px;
    overflow-y: auto;
    /* The end of the lane is not the page's: a wheel or a swipe past it does not scroll the host behind (review 15.12). */
    overscroll-behavior: contain;
    flex: 1 1 auto;
    min-height: 8em;
  }
  .lane > .spacer {
    flex: none;
    margin-top: -16px; /* the gap before it: an empty spacer takes no room */
    height: 0;
    pointer-events: none;
  }
  .msg {
    overflow-wrap: anywhere;
  }
  /* A person: a bubble on the right (polish 2). */
  .msg[data-role='me'] {
    align-self: flex-end;
    max-width: 82%;
    padding: 9px 13px;
    border-radius: 16px 16px 6px 16px;
    line-height: 1.45;
    background: var(--_soft);
  }
  .msg[data-role='assistant'] {
    align-self: stretch;
    display: grid;
    grid-template-columns: 24px minmax(0, 1fr);
    gap: 10px;
  }
  /* The AI: no bubble, its ✦ in a 24 px circle (polish 1). */
  .msg .mark {
    width: 24px;
    height: 24px;
    margin-top: 2px;
    border-radius: 50%;
    display: grid;
    place-items: center;
    background: var(--_voice-bg);
    color: var(--_ai);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
  }
  .msg .said {
    min-width: 0;
  }
  .msg[data-state='sending'] {
    opacity: 0.7;
  }
  .msg[data-state='failed'] {
    box-shadow: inset 0 0 0 1px var(--_danger);
  }
  .text {
    margin: 0;
    white-space: pre-wrap;
  }
  .msg[data-role='assistant'] .text {
    font-weight: 400;
    font-size: var(--_voice-size);
    line-height: 1.5;
    font-family: var(--_voice);
  }
  .text + .text,
  .notice {
    margin: 8px 0 0;
  }
  .notice {
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .steps {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    margin: 8px 0 0;
  }
  .step {
    display: inline-flex;
    gap: 8px;
    align-items: center;
    padding: 4px 12px 4px 8px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius-chip);
    background: var(--_soft);
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    color: var(--_muted);
    margin: 8px 8px 0 0;
  }
  .step .fn {
    color: var(--_accent);
  }
  .ref {
    display: block;
    margin: 12px 0 0;
  }
  /* One turn, one block (spec §4, 14.12): the answer, the cards, a refusal, the work - in that order. */
  .turn .answer:empty {
    display: none;
  }
  .working {
    margin: 0;
    font-family: var(--_voice);
    font-size: var(--_voice-size);
    font-style: italic;
    line-height: 1.5;
    color: var(--_muted);
  }
  /* Three dots in turn, 1.2 s (polish 8); still with reduced motion. */
  .dots span {
    display: inline-block;
    animation: vt-dot 1.2s infinite both;
  }
  .dots span:nth-child(2) {
    animation-delay: 0.15s;
  }
  .dots span:nth-child(3) {
    animation-delay: 0.3s;
  }
  @keyframes vt-dot {
    0%,
    80%,
    100% {
      opacity: 0.25;
    }
    40% {
      opacity: 1;
    }
  }
  @media (prefers-reduced-motion: reduce) {
    .dots span {
      animation: none;
      opacity: 0.6;
    }
  }
  .refused {
    margin: 10px 0 0;
    font-size: var(--_sm);
    color: var(--_danger);
  }
  .work {
    margin: 10px 0 0;
  }
  .work-line {
    all: unset;
    cursor: pointer;
    font-family: var(--vt-font, inherit);
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .work-line:hover {
    color: var(--_ink);
  }
  .work-line:focus-visible,
  .ref-chip:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
    border-radius: 4px;
  }
  .in-inbox {
    display: inline-flex;
    align-items: center;
    min-height: 24px;
    padding: 4px 0;
    color: var(--_ink);
    font-size: var(--_sm);
    text-decoration: underline;
    text-decoration-color: var(--_line);
    text-underline-offset: 3px;
    white-space: nowrap;
  }
  .in-inbox:hover {
    text-decoration-color: var(--_ink);
  }
  .ref-chip {
    all: unset;
    cursor: pointer;
    display: inline;
    padding: 1px 8px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius-chip);
    background: var(--_soft);
    font-family: var(--vt-font, inherit);
    font-size: 0.85em;
    color: var(--_ink);
    white-space: normal;
  }
  .quiet {
    align-self: center;
    font-size: var(--_sm);
    color: var(--_muted);
    text-align: center;
  }
  .failed {
    margin: 8px 0;
    color: var(--_danger);
    font-weight: 600;
  }
  .chat > .failed {
    padding: 0 22px;
  }
  .composer {
    display: grid;
    gap: 6px;
    padding: 10px 12px 12px;
    border-top: 1px solid var(--_line);
  }
  /* The box: a 14 px frame with the round Send inside; on focus an accent frame and a 3 px ring (polish 9). */
  .input-row {
    display: flex;
    align-items: flex-end;
    gap: 8px;
    padding: 6px 6px 6px 12px;
    border: 1px solid var(--_line);
    border-radius: 14px;
    background: var(--_bg);
  }
  .input-row:focus-within {
    border-color: var(--_accent);
    box-shadow: 0 0 0 3px color-mix(in srgb, var(--_accent) 18%, transparent);
  }
  textarea {
    flex: 1;
    min-height: 44px;
    padding: 6px 0;
    border: 0;
    outline: 0;
    background: transparent;
    color: var(--_ink);
    font: inherit;
    resize: none;
  }
  /* The box carries the focus (its accent frame and ring): no second outline inside it. */
  textarea:focus,
  textarea:focus-visible {
    outline: none;
  }
  /* Send: a round 32 px ↑ inside the box (the accent; the host's ink in host-blend). */
  .send {
    flex: none;
    display: grid;
    place-items: center;
    width: 32px;
    height: 32px;
    border: 0;
    border-radius: 50%;
    background: var(--_accent);
    color: var(--_on-accent);
    font-size: var(--_md);
    font-weight: 700;
    cursor: pointer;
  }
  .send:disabled {
    opacity: 0.45;
    cursor: default;
  }
  .send:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  /* The Enter hint: small, below, only while the box has the keyboard's focus. */
  .hint {
    display: none;
    margin: 0;
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .composer:focus-within .hint {
    display: block;
  }
  /* New conversation: a quiet action in the header; an icon with its name on a phone. */
  .new {
    display: inline-flex;
    gap: 4px;
    align-items: center;
    min-height: var(--_tap);
    font-size: var(--_sm);
  }
  .new .icon {
    display: none;
  }
  @container (max-width: 520px) {
    .head {
      padding: 12px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .lane {
      padding: 16px;
    }
    .msg[data-role='assistant'] .text {
      font-size: var(--_voice-phone);
    }
    .composer {
      padding: 12px 16px 16px;
    }
    .new .word {
      display: none;
    }
    .new .icon {
      display: inline;
      font-size: var(--_lg);
    }
  }
`;
