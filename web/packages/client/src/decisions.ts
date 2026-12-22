// Writes. The windows reach them only through guardWrites (U10): a person's click on that action's own button. A decision
// carries the version the person saw (If-Match, U9); the answer, or on 412 the change as it is now, goes into the cache.
import { endpoints } from './endpoints.js';
import { ApiError } from './http.js';
import { normalizeChange } from './normalize.js';
import { getChangeSet, withVersion } from './reads.js';
import type { Core } from './core.js';
import type { Change } from './types.js';

export type DecisionName = 'approve' | 'reject' | 'withdraw' | 'apply' | 'revert';

const DEFS = {
  approve: endpoints.approveChangeSet,
  reject: endpoints.rejectChangeSet,
  withdraw: endpoints.withdrawChangeSet,
  apply: endpoints.applyChangeSet,
  revert: endpoints.revertChangeSet,
} as const;

export async function decide(core: Core, name: DecisionName, id: string, version: number, body?: unknown): Promise<Change> {
  try {
    const { body: answer, etag } = await core.transport.send(DEFS[name], { params: { id }, version, body });
    const after = core.cache.put(withVersion(normalizeChange(answer, 'own'), etag));
    core.listsMayHaveChanged();
    // Take back answers the new change; the applied one moved on too.
    if (name === 'revert' && after.id !== id) void getChangeSet(core, id).catch(() => undefined);
    return after;
  } catch (e) {
    if (e instanceof ApiError) {
      // 412: nothing was done; the answer carries the change as it is now (U9).
      if (e.movedOn && e.problem.current) core.cache.put(normalizeChange(e.problem.current));
      // Already decided, or rights changed while the window was open: re-read so the window shows how it stands.
      else if (e.movedOn || e.status === 409 || e.status === 403 || e.status === 404 || e.status === 422)
        await getChangeSet(core, id).catch(() => undefined);
      // It moved on, or was decided elsewhere: the lists that show it may be out of date too.
      core.listsMayHaveChanged();
    }
    throw e;
  }
}

export async function propose(core: Core, action: string, args: unknown): Promise<Change> {
  const { body } = await core.transport.send(endpoints.proposeChangeSet, { body: { action, arguments: args } });
  return core.cache.put(normalizeChange(body, 'own'));
}
