// Session, Verify, the agent model, snippets and problems.
import type { AgentModel, Problem, Session, Snippet, VerifyResult } from '../types';
import { asPerson } from './changes';
import { isObj, get, str, strOrNull, num, numOrNull, arr, bool, rawText } from './json';

export function normalizeSession(v: unknown): Session {
  return {
    cellId: str(get(v, 'cellId')),
    created: bool(get(v, 'created')),
    expired: bool(get(v, 'expired')),
    restarted: bool(get(v, 'restarted')),
    typer: get(v, 'typer') === undefined ? true : bool(get(v, 'typer')),
    tokens: Object.fromEntries(['priya', 'nora', 'marcus'].filter((p) => typeof get(get(v, 'tokens'), p) === 'string').map((p) => [p, str(get(get(v, 'tokens'), p))])),
    idleMinutes: num(get(v, 'idleMinutes'), 60),
    currency: str(get(v, 'currency'), 'USD'),
    people: arr(get(v, 'people')).map((p) => ({
      id: asPerson(get(p, 'id')),
      name: str(get(p, 'name')),
      role: str(get(p, 'role')),
      mayApprove: bool(get(p, 'mayApprove')),
    })),
  };
}

export function normalizeVerify(v: unknown): VerifyResult {
  return {
    intact: bool(get(v, 'intact')),
    entries: num(get(v, 'entries')),
    results: arr(get(v, 'results')).map((r) => {
      const state = str(get(r, 'state'), bool(get(r, 'ok')) ? 'ok' : 'broken');
      return {
        seq: num(get(r, 'seq')),
        ok: bool(get(r, 'ok')),
        state: (['ok', 'broken', 'unchecked'].includes(state) ? state : 'unchecked') as 'ok',
        changeSetId: str(get(r, 'changeSetId')),
        event: str(get(r, 'event')),
        actor: str(get(r, 'actor')),
        hash: str(get(r, 'hash')),
        prevHash: str(get(r, 'prevHash')),
      };
    }),
    firstBroken: numOrNull(get(v, 'firstBroken')),
    detail: str(get(v, 'detail')),
    problems: arr(get(v, 'problems')).map((p) => str(p)),
  };
}
export function normalizeAgentModel(v: unknown): AgentModel {
  const raw = get(v, 'raw');
  const entityRaw = get(raw, 'describeEntity');
  return {
    actingFor: str(get(v, 'actingFor'), 'Priya Raman'),
    modelHash: str(get(v, 'modelHash')),
    entities: arr(get(v, 'entities')).map((e) => ({
      name: str(get(e, 'name')),
      description: strOrNull(get(e, 'description')),
      readOnly: bool(get(e, 'readOnly')),
      links: arr(get(e, 'links')).map((l) => str(l)),
      fields: arr(get(e, 'fields')).map((f) => ({
        name: str(get(f, 'name')),
        description: strOrNull(get(f, 'description')),
        sensitive: bool(get(f, 'sensitive')),
        readOnly: bool(get(f, 'readOnly')),
      })),
    })),
    canPropose: arr(get(v, 'canPropose')).map((a) => ({
      action: str(get(a, 'action')),
      label: str(get(a, 'label'), str(get(a, 'action'))),
      approvals: get(a, 'approvals') == null ? null : num(get(a, 'approvals')),
      rule: str(get(a, 'rule')),
    })),
    tools: arr(get(v, 'tools')).map((t) => str(t)),
    notVisible: arr(get(v, 'notVisible')).map((n) => {
      const kind = str(get(n, 'kind'), 'entity');
      return {
        name: str(get(n, 'name')),
        kind: (['entity', 'action', 'values'].includes(kind) ? kind : 'entity') as 'entity',
        reason: str(get(n, 'reason')),
      };
    }),
    raw: {
      describeModel: rawText(get(raw, 'describeModel')),
      describeEntity: isObj(entityRaw) ? Object.fromEntries(Object.entries(entityRaw).map(([k, x]) => [k, rawText(x)])) : {},
    },
  };
}
export function normalizeSnippets(v: unknown): Snippet[] {
  return arr(v).map((s) => {
    const h = get(s, 'highlights');
    return {
      name: str(get(s, 'name')),
      title: str(get(s, 'title')),
      path: str(get(s, 'path')),
      startLine: num(get(s, 'startLine'), 1),
      endLine: num(get(s, 'endLine'), 1),
      code: str(get(s, 'code')),
      highlights: isObj(h) ? Object.fromEntries(Object.entries(h).map(([k, x]) => [k, num(x)])) : {},
    };
  });
}

export function normalizeProblem(status: number, body: unknown): Problem {
  return {
    status,
    title: str(get(body, 'title'), `HTTP ${status}`),
    detail: strOrNull(get(body, 'detail')),
    type: str(get(body, 'type')) || undefined,
    code: str(get(body, 'code')) || undefined,
  };
}
