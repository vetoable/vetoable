// E2's people's words (ADR 0016 §18-19, s6/qa6-server): read as sent, and every fixture is a valid answer.
import { describe, expect, it } from 'vitest';
import spec from '../../../../openapi/vetoable.json';
import { normalizeChange } from '../src/normalize.js';
import { normalizeAuditEntry } from '../src/records.js';
import { normalizeRunSummary } from '../src/runs.js';
import { normalizeAgentProfile, normalizeAgentView } from '../src/agents.js';
import { wireChange } from './fixtures.js';
import { auditEntry } from './records-fixtures.js';
import { runSummary } from './runs-fixtures.js';
import { agentSees, profiles } from './agents-fixtures.js';
import { check } from './schema.js';

const s = (spec as { components: { schemas: Record<string, object> } }).components.schemas;
const stale = wireChange({
  status: 'Stale',
  canApprove: false,
  reason: 'Data changed since approval; propose again.',
  statusReason: { code: 'data-changed', params: {}, text: 'The data changed while it waited, so nothing was applied.' },
  changes: [{ entity: 'OrderLine', entityLabel: 'Order line', key: '4', kind: 'Modified', fields: [{ field: 'Qty', before: '2', after: '1' }] }],
});
const applied = wireChange({
  status: 'Applied',
  canApprove: false,
  canRevert: true,
  canTakeBack: false,
  noTakeBack: { code: 'messages-sent', params: {}, text: 'It can’t be taken back: the customer was already emailed.' },
});

describe("people's words from the server", () => {
  it('the fixtures are valid answers', () => {
    for (const c of [stale, applied, wireChange({ canRevert: true, canTakeBack: true, status: 'Applied' })]) expect(check(spec, s.PersonChangeSet!, c)).toEqual([]);
    expect(check(spec, s.AuditEntryView!, auditEntry(1, 'Proposed'))).toEqual([]);
    expect(check(spec, s.AgentRunSummary!, runSummary())).toEqual([]);
    expect(check(spec, s.AgentSees!, agentSees())).toEqual([]);
    expect(check(spec, s.AgentProfileView!, profiles().items[0])).toEqual([]);
  });

  it('a change: whether it can be taken back and why not, what the system decided, records by their label', () => {
    expect(normalizeChange(applied)).toMatchObject({ canTakeBack: false, noTakeBack: { code: 'messages-sent' }, can: { revert: true } });
    expect(normalizeChange(wireChange()).canTakeBack).toBe(false);
    const c = normalizeChange(stale);
    expect(c.statusReason).toEqual({ code: 'data-changed', params: {}, text: 'The data changed while it waited, so nothing was applied.' });
    expect(c.records[0]).toMatchObject({ entity: 'OrderLine', entityLabel: 'Order line', key: '4' });
    expect(normalizeChange({ ...wireChange(), changes: [{ entity: 'Order', key: '1', kind: 'Modified', fields: [] }] }).records[0]!.entityLabel).toBeNull();
  });

  it('the audit, runs and agents by name; the id when an older server sends no name', () => {
    expect(normalizeAuditEntry(auditEntry(1, 'Proposed'))).toMatchObject({ actor: 'sam via agent:assistant', actorName: 'Sam Ortiz', actorAgent: 'Northwind Assistant' });
    expect(normalizeAuditEntry({ ...auditEntry(2, 'Approved'), actorName: undefined, actorAgent: undefined })).toMatchObject({ actorName: 'priya', actorAgent: null });
    expect(normalizeRunSummary(runSummary())).toMatchObject({ agentName: 'Northwind Assistant', actingForName: 'Sam Ortiz' });
    expect(normalizeRunSummary({ ...runSummary(), agentName: undefined, actingForName: undefined })).toMatchObject({ agentName: 'assistant', actingForName: 'sam' });
    expect(normalizeAgentProfile(profiles().items[0])).toMatchObject({ id: 'agent:assistant', name: 'Northwind Assistant' });
    expect(normalizeAgentView(agentSees())).toMatchObject({ agentName: 'Northwind Assistant', actingForName: 'Sam Ortiz' });
  });
});
