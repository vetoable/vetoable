// Read for <vetoable-review-record> (ADR 0024 step 1): how the assistant is doing. For people who hold the right; 403 for anyone else.
import type { Core } from './core.js';
import { arr, get, num, str } from './normalize.js';
import { type ReviewRecord, type ReviewRecordQuery, type ReviewReason, type ReviewRow } from './shapes.js';
import { endpoints } from './endpoints.js';

function reason(v: unknown): ReviewReason {
  return { changeSetId: str(get(v, 'changeSetId')), at: str(get(v, 'atUtc')), reason: str(get(v, 'reason')), by: str(get(v, 'by')), title: str(get(v, 'title')) };
}

function row(v: unknown): ReviewRow {
  const rate = get(v, 'rightFirstTime');
  return {
    agent: str(get(v, 'agent')),
    agentName: str(get(v, 'agentName')) || str(get(v, 'agent')).replace(/^agent:/i, ''),
    action: str(get(v, 'action')),
    actionLabel: str(get(v, 'actionLabel')) || str(get(v, 'action')),
    suggested: num(get(v, 'suggested')),
    decided: num(get(v, 'decided')),
    applied: num(get(v, 'applied')),
    rejected: num(get(v, 'rejected')),
    withdrawn: num(get(v, 'withdrawn')),
    expired: num(get(v, 'expired')),
    failed: num(get(v, 'failed')),
    takenBack: num(get(v, 'takenBack')),
    redone: num(get(v, 'redone')),
    waiting: num(get(v, 'waiting')),
    rightFirstTime: typeof rate === 'number' && Number.isFinite(rate) ? rate : null,
    reasons: arr(get(v, 'reasons')).map(reason),
    moreReasons: get(v, 'moreReasons') === true,
  };
}

export function normalizeReviewRecord(v: unknown): ReviewRecord {
  return { from: str(get(v, 'fromUtc')), to: str(get(v, 'toUtc')), minDecided: num(get(v, 'minDecided'), 10), items: arr(get(v, 'items')).map(row) };
}

/** GET /review-record: counts per agent and action over a window (default the last 30 days). */
export async function getReviewRecord(core: Core, q: ReviewRecordQuery = {}): Promise<ReviewRecord> {
  const { body } = await core.transport.send(endpoints.getReviewRecord, { query: { agent: q.agent, action: q.action, from: q.from, to: q.to } });
  return normalizeReviewRecord(body);
}
