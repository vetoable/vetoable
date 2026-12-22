import { describe, expect, it } from 'vitest';
import { SCENES as STORY_SCENES, canNext, deriveTruth, initialView, shownScene, storyComplaintId, viewReducer, waitingHint, type Scene, type StoryTruth, type StoryView } from '../src/story/machine';
import type { ChangeStatus, SandboxState } from '../src/api/types';
import { STORY_COMPLAINT } from '../src/copy';
import { refundChange } from './fixtures';

// ---- server states, built from facts ----------------------------------------------------------------------------
type Facts = { complaint: boolean; proposal: ChangeStatus | null; replies: number; email: boolean; otherOnOrder: boolean };
const empty: SandboxState = { cellId: 'c', orders: [], changesets: [], feed: [], history: [], lastEventId: 0 };
function state(f: Facts): SandboxState {
  const feed: SandboxState['feed'] = [];
  const changesets: SandboxState['changesets'] = [];
  if (f.otherOnOrder) changesets.push({ ...refundChange(), id: 'other', status: 'waiting', orderId: 10249 });
  if (f.complaint) {
    feed.push({ kind: 'complaint', id: 'f1', at: '', complaintId: '1', orderId: 10249, amount: 49.9, text: STORY_COMPLAINT } as never);
    if (f.proposal) {
      feed.push({ kind: 'agentStep', id: 'f2', at: '', complaintId: '1', step: 'proposed', changesetId: 'cs1', lane: 'agent' } as never);
      changesets.push({ ...refundChange(), id: 'cs1', status: f.proposal, orderId: 10249 });
      if (f.email) feed.push({ kind: 'email', id: 'f3', at: '', changesetId: 'cs1' } as never);
    }
    for (let i = 0; i < f.replies; i++) feed.push({ kind: 'agentStep', id: `r${i}`, at: '', complaintId: '1', step: 'reply', lane: 'customer-chat:1' } as never);
  }
  return { ...empty, feed, changesets };
}
const STATUSES: (ChangeStatus | null)[] = [null, 'waiting', 'approved', 'applied', 'rejected', 'stale', 'failed', 'withdrawn', 'expired', 'taken-back'];
const ALL: Facts[] = [];
for (const complaint of [false, true])
  for (const proposal of STATUSES)
    for (const replies of [0, 1, 2])
      for (const email of [false, true])
        for (const otherOnOrder of [false, true]) ALL.push({ complaint, proposal, replies, email, otherOnOrder });
const SCENES: Scene[] = [1, 2, 3, 4, 5];
const view = (cursor: Scene | null, verified = false): StoryView => ({ mode: 'story', cursor, seen: cursor ?? 1, verified, autoplay: true });

describe('story derived from the server state (property: every combination of facts)', () => {
  it.each(ALL.map((f) => [JSON.stringify(f), f] as const))('%s', (_, f) => {
    const t = deriveTruth(state(f));
    const applied = f.complaint && f.proposal === 'applied';
    const proposed = f.complaint && !!f.proposal;
    // The furthest scene follows the data and nothing else.
    expect(t.furthest).toBe(applied ? 5 : proposed ? 3 : 1);
    expect(t.resume).toBeLessThanOrEqual(t.furthest);
    // Scene 1 is past only once proposed; scene 3 only once applied (or never: the refund closed).
    expect(canNext(1, t, false)).toBe(proposed);
    expect(canNext(3, t, false)).toBe(applied);
    expect(!!t.closed).toBe(proposed && !['waiting', 'approved', 'applied'].includes(f.proposal!));
    // No cursor and no Verify can show a scene the data has not reached; scene 5 goes on only after Verify here.
    for (const c of SCENES) {
      expect(shownScene(view(c), t)).toBeLessThanOrEqual(t.furthest);
      expect(shownScene(view(c, true), t) === 5).toBe(applied && c === 5);
    }
    // Next from any scene never jumps past the data, and the hint is there exactly when Next is not.
    for (const c of SCENES) {
      const at = shownScene(view(c), t);
      const after = viewReducer(view(c), { type: 'next', truth: t });
      if (after.mode === 'story') expect(shownScene(after, t)).toBeLessThanOrEqual(t.furthest);
      expect(!!waitingHint(at, t, false)).toBe(!canNext(at, t, false) && [1, 3, 5].includes(at));
    }
    // The order is busy (offer a fresh sandbox, type nothing) only when the story has not begun.
    expect(t.busyOrder).toBe(!f.complaint && f.otherOnOrder);
    // Two tabs reading the same state agree on everything derived.
    expect(deriveTruth(state(f))).toEqual(t);
  });
});

describe('a tab: cursor, links, replay', () => {
  const T = (stage: StoryTruth['stage']) => deriveTruth(state({
    complaint: stage !== 'fresh', proposal: stage === 'proposed' ? 'waiting' : stage === 'applied' ? 'applied' : stage === 'closed' ? 'rejected' : null,
    replies: 2, email: stage === 'applied', otherOnOrder: false,
  }));

  it('?scene links work only in dev builds, and only open views (clamped by the data)', () => {
    expect(initialView('?scene=free', true, null).mode).toBe('free');
    expect(initialView('?scene=free', false, null).mode).toBe('story'); // production: ignored
    expect(initialView('?scene=4', false, null).cursor).toBeNull();
    const linked = initialView('?scene=4', true, null);
    expect(shownScene(linked, T('fresh'))).toBe(1);
    expect(shownScene(linked, T('applied'))).toBe(4);
    expect(initialView('', false, 'free').mode).toBe('free'); // this tab's mode survives a reload; nothing else does
  });

  it('a tab arriving is placed where the data is; afterwards only the visitor moves it', () => {
    const v = viewReducer(view(null), { type: 'place', truth: T('proposed') });
    expect(v.cursor).toBe(2);
    expect(viewReducer(v, { type: 'place', truth: T('applied') }).cursor).toBe(2);
    expect(shownScene(viewReducer(view(1), { type: 'next', truth: T('proposed') }), T('proposed'))).toBe(2);
    expect(shownScene(viewReducer(view(3), { type: 'next', truth: T('proposed') }), T('proposed'))).toBe(3); // waits for Nora
    expect(viewReducer(view(5, true), { type: 'next', truth: T('applied') }).mode).toBe('free');
  });

  it('a reset clamps every tab back to what the fresh sandbox allows; Replay starts the story in every tab', () => {
    expect(shownScene(view(4), T('fresh'))).toBe(1);
    expect(viewReducer({ ...view(4, true), mode: 'free' }, { type: 'replay', byThisTab: false })).toEqual({ mode: 'story', cursor: 1, seen: 1, verified: false, autoplay: false });
    expect(viewReducer(view(4), { type: 'replay', byThisTab: true }).autoplay).toBe(true);
  });

  it('finds the story complaint in the data, so it is never filed twice', () => {
    const complaint = (id: string, text: string, orderId = 10249) => ({ kind: 'complaint' as const, id: 'f' + id, at: '', complaintId: id, orderId, amount: 49.9, text });
    expect(storyComplaintId({ ...empty, feed: [complaint('7', 'other text'), complaint('9', STORY_COMPLAINT)] })).toBe('9');
    expect(storyComplaintId({ ...empty, feed: [complaint('3', STORY_COMPLAINT, 10248)] })).toBeNull();
  });
});

describe('the story asks, in plain words (demo ideas, 13.12)', () => {
  it('the first scene asks whether you would trust AI with the refund; every scene has a plain guide', () => {
    expect(STORY_SCENES[0]!.caption).toBe('Would you trust AI with a $49.90 refund?');
    for (const s of STORY_SCENES) expect(s.guide.length).toBeGreaterThan(20);
    // no developer words in what a visitor reads first
    for (const s of STORY_SCENES) expect(`${s.caption} ${s.guide}`).not.toMatch(/<vetoable|@vetoable|API|endpoint|package/);
  });
});
