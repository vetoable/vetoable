// The state of the break-it scene being played: what the server answered, and the actions that make real requests.
import { errorText } from '../api/gesture';
import { useState } from 'react';
import type { ChangeSet, RevealResult, TamperResult, TrickResult } from '../api/types';
import { SETUP_COMPLAINTS, STORY_ORDER } from '../copy';
import { clientFor } from '../library/windows';
import { changesetFor, useSandboxCtx } from '../state/context';

export interface Run {
  complaintId: string | null;
  tamper: TamperResult | null;
  trickSummary?: TrickResult;
  revealSummary?: RevealResult;
  /** After the edit: the server's own check of the log (Vetoable's audit verify) found it broken. */
  logBroken?: boolean;
  error: string | null;
  busy: boolean;
}
export const NO_RUN: Run = { complaintId: null, tamper: null, error: null, busy: false };

/**
 * A waiting refund by Priya with one approval needed and none given yet: what "own", "stale" and "tamper" play with. The
 * stale scene needs a refund on the whole order (QA T5): only that one does a refund by hand on the order make stale -
 * a refund for an item writes only its own line.
 */
const waitingSmall = (wholeOrder: boolean) => (cs: ChangeSet | null | undefined) =>
  !!cs && cs.status === 'waiting' && cs.author.id === 'priya' && cs.required === 1 && cs.approvals.length === 0 && (!wholeOrder || cs.item === null);

export function useBreakIt(wholeOrder = false) {
  const { api, data } = useSandboxCtx();
  const [run, setRun] = useState<Run>(NO_RUN);
  const runCs = changesetFor(data, run.complaintId);
  const fits = waitingSmall(wholeOrder);
  const existing = [...data.changesets].reverse().find(fits) ?? null;
  const target = fits(runCs) ? runCs : existing;

  const call = async (fn: () => Promise<Partial<Run> | void>) => {
    setRun((r) => ({ ...r, busy: true, error: null }));
    try {
      const patch = (await fn()) ?? {};
      setRun((r) => ({ ...r, ...patch, busy: false }));
    } catch (e) {
      setRun((r) => ({ ...r, busy: false, error: errorText(e, e instanceof Error ? e.message : undefined) }));
    }
  };

  const actions = {
    /** A small refund to play with: through the chat, so one already waiting or refunded is never asked for again. */
    setupWaiting: () =>
      call(async () => {
        for (const text of SETUP_COMPLAINTS) {
          const r = await api.chat(STORY_ORDER, text);
          if (r.understood && r.complaintId) return { complaintId: r.complaintId };
        }
        throw new Error('Everything on this order is already refunded or waiting. Press Reset for a fresh shop.');
      }),
    /** The two break-it endpoints answer when the assistant is done; the chat streams meanwhile. */
    trick: () =>
      call(async () => {
        const r = await api.breakTrick();
        return { complaintId: r.complaintId, trickSummary: r };
      }),
    reveal: () =>
      call(async () => {
        const r = await api.breakReveal();
        return { complaintId: r.complaintId, revealSummary: r };
      }),
    tamper: () =>
      call(async () => {
        const t = await api.tamper();
        // The check is a read of Vetoable's own API (what <vetoable-audit> shows), as the store manager.
        const check = await clientFor('nora').verifyAudit().catch(() => null);
        return { tamper: t, logBroken: !!check && !check.intact };
      }),
    clear: () => setRun(NO_RUN),
  };

  return { run, runCs, target, actions };
}
