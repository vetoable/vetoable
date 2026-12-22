// Fixed texts from the design (EN, as on screen).
export const STORY_ORDER = 10249;
export const STORY_COMPLAINT = 'The vase arrived broken. I want my money back.';
/** The refund the complaint form asks for (the vase line). */
export const STORY_AMOUNT = 49.9;
/** Small refunds for break-it set-ups (each up to $500: one approval), tried in this order through the chat. */
// A refund on the order as a whole (no item named): the one a refund by hand on the order makes stale (break-it "stale").
export const SETUP_COMPLAINTS: string[] = ['The parcel arrived two days late. Please refund $15 on the order.'];
export const GITHUB_URL = 'https://github.com/vetoable';
export const QUICKSTART_URL = 'https://vetoable.dev/#start';
/** "Request access": a link that opens the visitor's own mail app to the project's address; the sandbox sends nothing. */
export const CONTACT_EMAIL = 'hello@vetoable.dev';
export const REQUEST_ACCESS_URL = `mailto:${CONTACT_EMAIL}?subject=${encodeURIComponent('Vetoable access')}`;

/**
 * When the story's complaint starts to type and is sent, in ms after the shop is on screen. The assistant must have answered within 7 s of the shop
 * being on screen (e2e/story.spec.ts: a product claim, never a test budget): tests/story-timing.test.ts keeps at least 0.5 s of margin (it was 0.15 s), so a busy
 * machine's timer lateness does not turn the claim into a flaky test.
 */
export const STORY_TYPE_AT = 1000;
export const STORY_SEND_AT = 2400;
