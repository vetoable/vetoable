// The styling contract (the windows' visual spec v2, §1; public API: renaming a token or a part is a major version):
//   type    --vt-font (people, the interface) --vt-font-voice (titles, what the AI writes) --vt-mono (tools, values, keys,
//           time). The windows never fetch a font: a host that has Archivo and Fraunces sets these (the sandbox does);
//           without them, system fonts.
//   scale   --vt-text-xs 12 · --vt-text-sm 13.5 · --vt-text-md 15 · --vt-text-voice 17.5 · --vt-text-lg 22 ·
//           --vt-text-row 17 · --vt-text-empty 20 (px); nothing else (a test checks every text element).
//   rhythm  --vt-space (4px: only 4 8 12 16 22 26) --vt-radius-card 18 --vt-radius-block 12 --vt-radius-chip 999
//           --vt-radius-code 6 --vt-shadow
//   colour  the "graphite" palette (the founder's choice, 13.12.2026; the same values as the site and the sandbox):
//           --vt-bg --vt-surface --vt-soft --vt-line --vt-ink --vt-muted; one job each: --vt-accent (magenta: the AI
//           and actions, links, focus, stage icons; without it the host's ink, magenta only on the ✦ AI mark)
//           --vt-on-accent --vt-voice-bg (the AI's mark, waiting, empty states)
//           --vt-emerald (a person's decision and the result: approved/applied, ✓, the diff's "after") with
//           --vt-emerald-soft --vt-danger (only removed, rejected, errors, a rule's refusal, Reject) --vt-warn (only
//           ***, hidden, out of date, stale) with --vt-warn-soft; --vt-add is the old name of --vt-emerald
//   parts   card title status diff diff-row before after effects actions button button-primary reason (+ per window)
// Colours follow the HOST page's color-scheme through light-dark() - inherited, never the OS on their own: a page that
// declares nothing is light, a dark page (color-scheme: dark, or "light dark" to follow the OS itself) makes them dark;
// theme="light|dark" on the element overrides it (eShop: dark cards on a white shop when the Mac was dark).
import { css } from 'lit';

// --_vt-base is a length the browser resolves once, at each window (its host's size, or --vt-text-md): the scale is
// that size times a ratio, so it follows the page without compounding inside nested parts.
try {
  CSS.registerProperty({ name: '--_vt-base', syntax: '<length>', inherits: true, initialValue: '15px' });
} catch {
  // registered already (another copy of the windows on the page), or a browser without it: the ratios still hold
}

export const theme = css`
  :host {
    /* type: the host's own font and size unless it sets the tokens (the windows blend into the page they are in) */
    --_voice: var(--vt-font-voice, inherit);
    --_mono: var(--vt-mono, ui-monospace, 'SF Mono', SFMono-Regular, Menlo, monospace);
    --_vt-base: var(--vt-text-md, 1em);
    --_xs: var(--vt-text-xs, calc(var(--_vt-base) * 0.8));
    --_sm: var(--vt-text-sm, calc(var(--_vt-base) * 0.9));
    --_md: var(--_vt-base);
    --_voice-size: var(--vt-text-voice, calc(var(--_vt-base) * 1.1667));
    --_lg: var(--vt-text-lg, calc(var(--_vt-base) * 1.4667));
    --_row: var(--vt-text-row, calc(var(--_vt-base) * 1.1333));
    --_title-compact: calc(var(--_vt-base) * 1.2);
    --_empty: var(--vt-text-empty, calc(var(--_vt-base) * 1.3333));
    --_lg-phone: calc(var(--_vt-base) * 1.3333);
    --_voice-phone: calc(var(--_vt-base) * 1.1);
    /* rhythm and shape */
    --_u: var(--vt-space, 4px);
    --_space: calc(var(--_u) * 4);
    --_radius-card: var(--vt-radius-card, 18px);
    --_radius: var(--vt-radius-block, 12px);
    --_radius-chip: var(--vt-radius-chip, 999px);
    --_radius-code: var(--vt-radius-code, 6px);
    --_shadow: var(--vt-shadow, 0 1px 2px light-dark(rgb(21 23 26 / 0.05), rgb(0 0 0 / 0.5)), 0 8px 24px light-dark(rgb(21 23 26 / 0.06), transparent));
    /* surfaces: graphite */
    --_page: var(--vt-bg, light-dark(#ffffff, #111214));
    --_bg: var(--vt-surface, light-dark(#ffffff, #191b1e));
    --_soft: var(--vt-soft, light-dark(#f4f5f7, #212428));
    --_line: var(--vt-line, light-dark(#e2e5e9, #30343a));
    --_ink: var(--vt-ink, light-dark(#15171a, #eceef1));
    --_muted: var(--vt-muted, light-dark(#5d6470, #a3a9b1));
    /* meaning: one job per colour; accents only on small marks, never large neighbouring fills */
    /* the accent is the host's (--vt-accent); without one, its ink: Approve, links, focus and the chosen row are neutral.
       Magenta stays only on the small AI mark (✦), unless the host's accent takes it too. */
    --_accent: var(--vt-accent, var(--_ink));
    --_on-accent: var(--vt-on-accent, var(--_bg));
    --_ai: var(--vt-accent, light-dark(#b0106a, #ff6bbd));
    --_voice-bg: var(--vt-voice-bg, color-mix(in srgb, var(--_accent) 8%, var(--_bg)));
    --_emerald: var(--vt-emerald, var(--vt-add, light-dark(#0b7a50, #3fd99a)));
    --_emerald-soft: var(--vt-emerald-soft, light-dark(#e2f4eb, #143326));
    --_danger: var(--vt-danger, light-dark(#b42329, #ff7d7d));
    --_warn: var(--vt-warn, light-dark(#875800, #f0c46a));
    --_warn-soft: var(--vt-warn-soft, light-dark(#fbf0d9, #33291a));
    /* old names, kept: the new value is emerald */
    --_add: var(--_emerald);
    --_add-ink: var(--_emerald);
    --_add-bg: var(--_emerald-soft);
    --_del-ink: var(--_danger);
    --_del-bg: color-mix(in srgb, var(--_danger) 10%, var(--_bg));
    --_warn-ink: var(--_warn);
    --_warn-bg: var(--_warn-soft);
    --_tap: 44px;
    display: block;
    font-family: var(--vt-font, inherit);
    font-size: var(--vt-text-md, inherit);
    color: var(--_ink);
    line-height: 1.55;
    container-type: inline-size;
  }
  :host([theme='light']) {
    color-scheme: light;
  }
  :host([theme='dark']) {
    color-scheme: dark;
  }
  :host([hidden]) {
    display: none;
  }
  * {
    box-sizing: border-box;
  }
  .vh {
    position: absolute;
    width: 1px;
    height: 1px;
    overflow: hidden;
    clip-path: inset(50%);
    white-space: nowrap;
  }
  .muted {
    color: var(--_muted);
  }
  button,
  input,
  textarea,
  select {
    font: inherit;
  }
  /* A section's label: xs, upper case, muted. */
  .eyebrow {
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--_muted);
  }
  .btn {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    gap: calc(var(--_u) * 2);
    min-height: var(--_tap);
    padding: 0 18px;
    border-radius: var(--_radius);
    border: 1px solid var(--_line);
    background: var(--_bg);
    color: var(--_ink);
    font-weight: 600;
    font-size: var(--_md);
    line-height: 1;
    cursor: pointer;
  }
  .btn.primary {
    background: var(--_accent);
    border-color: var(--_accent);
    color: var(--_on-accent);
  }
  /* Reject: danger text on the surface, never a red block. */
  .btn.danger {
    color: var(--_danger);
  }
  /* Reject leading (out of date): still red words on the surface, with a red edge. */
  .btn.danger.lead {
    border-color: var(--_danger);
  }
  .btn:disabled {
    opacity: 0.6;
    cursor: progress;
  }
  /* A shortcut, shown in its button only where there is a keyboard. */
  kbd {
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
    font-family: var(--_mono);
    border: 1px solid color-mix(in srgb, currentColor 35%, transparent);
    border-bottom-width: 2px;
    border-radius: 5px;
    padding: 2px 5px;
    color: inherit;
  }
  @media not ((hover: hover) and (pointer: fine)) {
    kbd {
      display: none;
    }
  }
  @container (max-width: 520px) {
    kbd {
      display: none;
    }
  }
  :focus-visible,
  .btn:focus-visible,
  .linkish:focus-visible,
  [tabindex]:focus-visible,
  input:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  .linkish {
    padding: 0;
    border: 0;
    background: none;
    color: var(--_accent);
    font: inherit;
    font-weight: 600;
    text-align: left;
    cursor: pointer;
    text-decoration: underline;
    text-decoration-thickness: 1px;
    text-underline-offset: 3px;
    overflow-wrap: anywhere;
    min-height: 32px;
  }
  /* A status pill: xs 600, radius 6, a stage icon before the words (icons.ts). */
  .pill {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    padding: 4px 7px;
    border-radius: var(--_radius-code);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
    background: var(--_soft);
    border: 1px solid var(--_line);
    color: var(--_ink);
    white-space: nowrap;
  }
  .pill svg {
    width: 16px;
    height: 11px;
    flex: none;
  }
  .pill[data-status='waiting'],
  .pill[data-status='proposed'] {
    color: var(--_accent);
    border-color: color-mix(in srgb, var(--_accent) 30%, transparent);
    background: var(--_voice-bg);
  }
  .pill[data-status='approved'],
  .pill[data-status='applied'] {
    color: var(--_emerald);
    border-color: color-mix(in srgb, var(--_emerald) 30%, transparent);
    background: var(--_emerald-soft);
  }
  .pill[data-status='rejected'],
  .pill[data-status='failed'] {
    color: var(--_danger);
  }
  .pill[data-status='stale'],
  .pill[data-status='out-of-date'],
  .pill[data-status='hidden'] {
    color: var(--_warn);
    border-color: color-mix(in srgb, var(--_warn) 30%, transparent);
    background: var(--_warn-soft);
  }
  /* Time: mono xs muted, at the end of a row. */
  .time {
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    color: var(--_muted);
    white-space: nowrap;
  }
  /* The AI's mark: a small accent sparkle on its wash. */
  .ai {
    display: inline-grid;
    place-items: center;
    padding: 0 6px;
    border-radius: var(--_radius-code);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.04em;
    background: var(--_voice-bg);
    color: var(--_ai);
    vertical-align: 0.1em;
  }
  .banner {
    margin: 0;
    padding: 8px var(--_space);
    font-size: var(--_sm);
    background: var(--_warn-bg);
    color: var(--_warn-ink);
  }
`;
