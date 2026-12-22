// Reads: they change nothing a person decides, so the windows call them freely. Every change in an answer goes through
// the cache (U2), so a list never shows an older copy than a card.
import { endpoints, versionOfETag } from './endpoints.js';
import { ApiError } from './http.js';
import { arr, bool, get, isObj, normalizeChange, normalizePage, str } from './normalize.js';
import { type Meta } from './shapes.js';
import type { Core } from './core.js';
import type { Change, ListQuery, Page, PersonChangeSetWire } from './types.js';

/** The ETag is the truth about the version when the body and the header ever disagree. */
export function withVersion(c: Change, etag: string | null): Change {
  const v = versionOfETag(etag);
  return v !== null && v > c.version ? { ...c, version: v } : c;
}

/** GET /meta; null while the server does not have it (404/405). */
export async function readMeta(core: Core): Promise<Meta | null> {
  try {
    const { body } = await core.transport.send(endpoints.getMeta);
    const features = get(body, 'features');
    const me = get(body, 'me');
    const can = get(body, 'can');
    return {
      apiVersion: str(get(body, 'apiVersion')),
      features: isObj(features) ? Object.fromEntries(Object.entries(features).map(([k, v]) => [k, bool(v)])) : {},
      me: isObj(me)
        ? { id: str(get(me, 'id')), name: str(get(me, 'name'), str(get(me, 'id'))), kind: str(get(me, 'kind'), 'person'), staff: bool(get(me, 'staff')) }
        : null,
      // Missing rights are no rights: a window that relies on them still gets the server's 403.
      can: { readAudit: bool(get(can, 'readAudit')), viewAgentRuns: bool(get(can, 'viewAgentRuns')), administer: bool(get(can, 'administer')), viewReviewRecord: bool(get(can, 'viewReviewRecord')), viewSettings: bool(get(can, 'viewSettings')),
        rights: isObj(get(can, 'rights')) ? Object.fromEntries(Object.entries(get(can, 'rights') as object).map(([k, v]) => [k, bool(v)])) : {} },
      seam: typeof get(body, 'seam') === 'number' ? (get(body, 'seam') as number) : 0,
      seamLevel: typeof get(body, 'seamLevel') === 'number' ? (get(body, 'seamLevel') as number) : 0,
      packages: arr(get(body, 'packages')).filter(isObj).map((p) => ({ id: str(get(p, 'id')), name: str(get(p, 'name')), version: str(get(p, 'version')),
        features: arr(get(p, 'features')).map((f) => str(f)), rights: arr(get(p, 'rights')).map((r) => str(r)) })),
      extensions: arr(get(body, 'extensions')).filter(isObj).map((x) => ({ id: str(get(x, 'id')), title: str(get(x, 'title')), group: str(get(x, 'group')) === 'admin' ? 'admin' as const : 'main' as const,
        script: str(get(x, 'script')), element: str(get(x, 'element')), right: get(x, 'right') == null ? null : str(get(x, 'right')),
        cardSource: get(x, 'cardSource') == null ? null : str(get(x, 'cardSource')), cardElement: get(x, 'cardElement') == null ? null : str(get(x, 'cardElement')) })),
    };
  } catch (e) {
    if (e instanceof ApiError && (e.status === 404 || e.status === 405)) return null;
    throw e;
  }
}

export async function listChangeSets(core: Core, q: ListQuery = {}): Promise<Page<Change>> {
  const { body } = await core.transport.send(endpoints.listChangeSets, {
    query: {
      view: q.view,
      status: q.status && q.status.length > 0 && q.view !== 'waiting-for-me' ? q.status.join(',') : undefined,
      cursor: q.cursor ?? undefined,
      limit: q.limit,
    },
  });
  const page = normalizePage(body, (v) => normalizeChange(v, 'list'));
  return { items: page.items.map((c) => core.cache.put(c)), next: page.next };
}

/** A 404 tells the windows the change is no longer this person's. */
export async function getChangeSet(core: Core, id: string): Promise<Change> {
  try {
    const { body, etag } = await core.transport.send<PersonChangeSetWire>(endpoints.getChangeSet, { params: { id } });
    return core.cache.put(withVersion(normalizeChange(body, 'own'), etag));
  } catch (e) {
    if (e instanceof ApiError && e.status === 404) core.cache.forget(id);
    throw e;
  }
}
