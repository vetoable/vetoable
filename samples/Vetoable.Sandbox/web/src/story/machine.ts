// The story, derived (README "The story: one source of truth"). The cell's server state is the only truth: deriveTruth()
// reads the story's complaint, its change and that change's status from it. A tab keeps only a cursor - which of the
// scenes the data allows it is viewing - and whether Verify passed here. Nothing in this file makes a request.
import type { SandboxState } from '../api/types';
import { changesetFor, isComplaint, isEmail, isReply } from '../state/context';
import { STORY_COMPLAINT, STORY_ORDER } from '../copy';

export type Scene = 1 | 2 | 3 | 4 | 5;
/** caption: the one question each scene asks the visitor; guide: what to look at, in plain words (the technical notes are
 * behind "Show what Vetoable adds"). */
export const SCENES: { n: Scene; title: string; caption: string; guide: string }[] = [
  { n: 1, title: 'The shop', caption: 'Would you trust AI with a $49.90 refund?',
    guide: 'A customer writes to support about a broken vase. The assistant can ask for a refund — a person decides.' },
  { n: 2, title: "The assistant's work", caption: 'The assistant asked for $49.90. It didn’t pay it.',
    guide: 'Here is everything the AI did: what it looked up and what it asked for. Then select Next to review the refund.' },
  { n: 3, title: 'The approval', caption: 'Would you approve this refund?',
    guide: 'You are Nora, the store manager. Check the amount and who gets the email before you decide.' },
  { n: 4, title: 'Back to the customer', caption: 'The shop refunded $49.90.',
    guide: 'Exactly what Nora approved, nothing more. Only now does the email leave the shop.' },
  { n: 5, title: 'The audit log', caption: 'Can you prove what happened?',
    guide: 'Every step — asked, approved, refunded — is in a log nobody can quietly edit. Press “Check the log” to see.' },
];

/** Where the story stands on the server: no complaint, sent, proposed (waiting), applied, or closed without being applied. */
export type Stage = 'fresh' | 'sent' | 'proposed' | 'applied' | 'closed';

export interface StoryTruth {
  stage: Stage;
  complaintId: string | null;
  changesetId: string | null;
  /** The assistant answered the story's complaint in the chat. */
  replied: boolean;
  /** The customer was emailed and told (scene 4 is complete). */
  notified: boolean;
  /** rejected, stale, failed, withdrawn, expired, taken back: the story's refund ended without being applied. */
  closed: string | null;
  /** The furthest scene the data allows. */
  furthest: Scene;
  /** The scene a tab arriving now starts at. */
  resume: Scene;
  /** No story complaint yet, but this order already has refunds from free play: offer a fresh sandbox, type nothing. */
  busyOrder: boolean;
}

const FURTHEST: Record<Stage, Scene> = { fresh: 1, sent: 1, proposed: 3, closed: 3, applied: 5 };
const RESUME: Record<Stage, Scene> = { fresh: 1, sent: 1, proposed: 2, closed: 3, applied: 4 };

/** The story's own complaint (the vase on order 10249, sent through the shop chat), if this sandbox has it. */
export function storyComplaintId(data: SandboxState): string | null {
  const c = data.feed.find((f) => isComplaint(f) && f.orderId === STORY_ORDER && f.text === STORY_COMPLAINT);
  return c && isComplaint(c) ? c.complaintId : null;
}

export function deriveTruth(data: SandboxState): StoryTruth {
  const complaintId = storyComplaintId(data);
  const cs = changesetFor(data, complaintId);
  const chats = complaintId ? data.feed.filter(isReply).filter((c) => c.complaintId === complaintId) : [];
  const closed = cs && !['waiting', 'proposed', 'approved', 'applied'].includes(cs.status) ? cs.status.replace('-', ' ') : null;
  const stage: Stage = !complaintId ? 'fresh' : !cs ? 'sent' : cs.status === 'applied' ? 'applied' : closed ? 'closed' : 'proposed';
  return {
    stage,
    complaintId,
    changesetId: cs?.id ?? null,
    replied: chats.length > 0,
    notified: !!cs && data.feed.some((f) => isEmail(f) && f.changesetId === cs.id) && chats.length > 1,
    closed,
    furthest: FURTHEST[stage],
    resume: RESUME[stage],
    busyOrder: stage === 'fresh' && data.changesets.some((c) => c.orderId === STORY_ORDER && !['rejected', 'withdrawn'].includes(c.status)),
  };
}

/** What one tab keeps: story or free play, its cursor (null until placed), the furthest scene it has shown, Verify. */
export interface StoryView {
  mode: 'story' | 'free';
  cursor: Scene | null;
  seen: Scene;
  verified: boolean;
  /** This tab may type the scene-1 message itself (false when another tab's Replay brought it here). */
  autoplay: boolean;
}

export type ViewEvent =
  | { type: 'place'; truth: StoryTruth }
  | { type: 'next'; truth: StoryTruth }
  | { type: 'back'; truth: StoryTruth }
  | { type: 'goto'; scene: Scene; truth: StoryTruth }
  | { type: 'skip' }
  | { type: 'enter' }
  | { type: 'verified'; intact: boolean }
  /** byThisTab: this tab pressed Replay (it may type the message); otherwise another tab did. */
  | { type: 'replay'; byThisTab: boolean };

const clamp = (n: number, max: Scene): Scene => Math.min(Math.max(1, n), max) as Scene;

/** The scene shown: the cursor, never past what the data allows. */
export function shownScene(v: StoryView, t: StoryTruth): Scene {
  return clamp(v.cursor ?? t.resume, t.furthest);
}

/**
 * Can the visitor go on? Not past the data's furthest scene; from scene 5 (shown only once applied) into free play. The
 * log's check is Vetoable's own window now (record history, "Check the log"), so Verify is offered, not required.
 */
export function canNext(scene: Scene, t: StoryTruth, _verified: boolean): boolean {
  return scene < t.furthest || scene === 5;
}

/** What the forward button says when the scene waits for the visitor. */
export function waitingHint(scene: Scene, t: StoryTruth, verified: boolean): string | null {
  if (canNext(scene, t, verified)) return null;
  if (scene === 1) return t.stage === 'sent' ? 'The assistant is working…' : 'Send the message to continue';
  if (scene === 3) return t.closed ? `This refund was ${t.closed}: start again or go to free play` : 'Approve the refund to continue';
  return null;
}

/**
 * The first view of a tab. Dev and test builds only (devLinks): ?scene=free opens free play, ?scene=N puts the cursor at N
 * (clamped by the data like any cursor: a link opens a view, it never acts). Otherwise this tab's mode, else the story.
 */
export function initialView(search: string, devLinks: boolean, savedMode: 'story' | 'free' | null): StoryView {
  const q = devLinks ? new URLSearchParams(search).get('scene') : null;
  if (q === 'free' || q === '6') return { mode: 'free', cursor: null, seen: 1, verified: false, autoplay: true };
  const n = Number(q);
  if (n >= 1 && n <= 5) return { mode: 'story', cursor: n as Scene, seen: n as Scene, verified: false, autoplay: true };
  return { mode: savedMode ?? 'story', cursor: null, seen: 1, verified: false, autoplay: true };
}

export function viewReducer(v: StoryView, e: ViewEvent): StoryView {
  switch (e.type) {
    case 'place': {
      if (v.cursor !== null) return v;
      const at = shownScene(v, e.truth);
      return { ...v, cursor: at, seen: Math.max(v.seen, at) as Scene };
    }
    case 'next': {
      const at = shownScene(v, e.truth);
      if (v.mode !== 'story' || !canNext(at, e.truth, v.verified)) return v;
      if (at === 5) return { ...v, mode: 'free' };
      const to = (at + 1) as Scene;
      return { ...v, cursor: to, seen: Math.max(v.seen, to) as Scene };
    }
    case 'back':
      return { ...v, cursor: clamp(shownScene(v, e.truth) - 1, e.truth.furthest) };
    case 'goto':
      return e.scene <= e.truth.furthest ? { ...v, cursor: e.scene } : v;
    case 'skip':
      return { ...v, mode: 'free' };
    case 'enter':
      return { ...v, mode: 'story', cursor: null };
    case 'verified':
      return { ...v, verified: v.verified || e.intact };
    case 'replay':
      return { mode: 'story', cursor: 1, seen: 1, verified: false, autoplay: e.byThisTab };
  }
}

const MODE_KEY = 'vetoable-sandbox-mode';

/** Story or free play, per tab (sessionStorage): the only thing kept across a reload. Never progress. */
export function loadMode(): 'story' | 'free' | null {
  try {
    const m = sessionStorage.getItem(MODE_KEY);
    return m === 'story' || m === 'free' ? m : null;
  } catch {
    return null;
  }
}

export function saveMode(mode: 'story' | 'free'): void {
  try {
    sessionStorage.setItem(MODE_KEY, mode);
  } catch {
    /* private mode: the tab simply starts with the story */
  }
}
