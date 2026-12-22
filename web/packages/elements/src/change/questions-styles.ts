// The questions thread's CSS on the --vt-* tokens (visual spec §4 "Questions about a suggestion"): a quiet line that opens
// it, questions as a record (no bubbles, people's voice), the assistant's explanation on a soft plate with its mark, facts
// as mono chips, the box like the chat's with a round Send inside. Amber only for "hidden for you".
import { css } from 'lit';

export const questionStyles = css`
  .questions {
    margin: 0;
    padding: 4px 26px 22px;
    border-top: 1px solid var(--_line);
  }
  .q-toggle {
    all: unset;
    box-sizing: border-box;
    display: inline-flex;
    align-items: center;
    gap: 6px;
    min-height: var(--_tap);
    cursor: pointer;
    font-family: var(--vt-font, inherit);
    font-size: var(--_sm);
    font-weight: 600;
    color: var(--_muted);
  }
  .q-toggle:hover {
    color: var(--_ink);
  }
  .q-toggle:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
    border-radius: 4px;
  }
  .q-body {
    display: grid;
    gap: 16px;
  }
  .q-thread {
    list-style: none;
    margin: 0;
    padding: 0;
    display: grid;
    gap: 22px;
  }
  .q-turn {
    display: grid;
    gap: 4px;
    min-width: 0;
    /* Brought to the top after its answer: clear of a dialog's sticky Close bar (or a host's fixed header). */
    scroll-margin-top: 64px;
  }
  .q-meta {
    margin: 0;
    font-size: var(--_xs);
    line-height: 1.4;
    color: var(--_muted);
  }
  .q-text {
    margin: 0;
    font-size: var(--_md);
    overflow-wrap: anywhere;
    white-space: pre-wrap;
  }
  .q-turn[data-state='sending'] {
    opacity: 0.75;
  }
  .q-state {
    margin: 4px 0 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  /* Hidden for you: the answer used data this person may not read (amber, like every "hidden"). */
  .q-state[data-state='hidden-for-you'] {
    padding: 12px 16px;
    border-radius: var(--_radius);
    background: var(--_warn-bg);
    color: var(--_warn-ink);
  }
  .working {
    margin: 4px 0 0;
    font-family: var(--_voice);
    font-size: var(--_voice-size);
    font-style: italic;
    line-height: 1.6;
    color: var(--_muted);
  }
  /* The assistant's explanation: a plate, never a button; Approve and Reject are only in the decision row above. */
  .answer {
    display: grid;
    grid-template-columns: 28px minmax(0, 1fr);
    gap: 12px;
    margin-top: 8px;
    padding: 16px;
    border-radius: var(--_radius);
    background: var(--_soft);
  }
  .answer .mark {
    width: 28px;
    height: 28px;
    border-radius: 50%;
    display: grid;
    place-items: center;
    background: var(--_voice-bg);
    color: var(--_ai);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
  }
  .answer .body {
    display: grid;
    gap: 8px;
    min-width: 0;
  }
  .answer .eyebrow {
    margin: 0;
  }
  .answer .said {
    margin: 0;
    font-family: var(--_voice);
    font-size: var(--_voice-size);
    line-height: 1.6;
    overflow-wrap: anywhere;
    white-space: pre-wrap;
  }
  .facts {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .fact {
    display: inline-block;
    max-width: 100%;
    padding: 2px 8px;
    border-radius: var(--_radius-code);
    border: 1px solid var(--_line);
    background: var(--_bg);
    font-family: var(--_mono);
    font-size: var(--_xs);
    line-height: 1.4;
    color: var(--_ink);
    overflow-wrap: anywhere;
  }
  /* "+2 more": plain text beside the chips, not a chip. */
  .facts-more {
    align-self: center;
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .basis {
    margin: 0;
    font-size: var(--_xs);
    line-height: 1.4;
    color: var(--_muted);
  }
  .q-box {
    display: grid;
    gap: 8px;
  }
  .q-field {
    position: relative;
  }
  .q-field textarea {
    display: block;
    width: 100%;
    min-height: 66px;
    padding: 12px 56px 12px 16px;
    border: 1px solid var(--_line);
    border-radius: 14px;
    background: var(--_bg);
    color: var(--_ink);
    resize: vertical;
  }
  .q-field textarea:focus-visible {
    border-color: var(--_accent);
    outline: 3px solid color-mix(in srgb, var(--_accent) 18%, transparent);
    outline-offset: 0;
  }
  .q-send {
    position: absolute;
    right: 8px;
    bottom: 8px;
    width: 32px;
    height: 32px;
    padding: 0;
    display: grid;
    place-items: center;
    border: 0;
    border-radius: 50%;
    background: var(--_accent);
    color: var(--_on-accent);
    font-size: var(--_md);
    line-height: 1;
    cursor: pointer;
  }
  .q-send:disabled {
    opacity: 0.6;
    cursor: progress;
  }
  .q-send:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  /* A calm refusal (decided, the limit, the assistant away): words, not an alarm. */
  .q-error {
    margin: 0;
    font-size: var(--_sm);
    color: var(--_ink);
  }
  @container (max-width: 520px) {
    .questions {
      padding: 4px 16px 16px;
    }
    .answer {
      padding: 12px;
      gap: 8px;
      grid-template-columns: 24px minmax(0, 1fr);
    }
    .answer .mark {
      width: 24px;
      height: 24px;
    }
    .answer .said,
    .working {
      font-size: var(--_voice-phone);
    }
    .q-send {
      width: 44px;
      height: 44px;
      right: 4px;
      bottom: 4px;
    }
  }
`;
