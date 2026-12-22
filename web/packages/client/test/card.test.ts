// The card's fields as the server writes them: every field carries now (null when the database agrees with before),
// outOfDate is sent, effects carry text.
import { describe, expect, it } from 'vitest';
import spec from '../../../../openapi/vetoable.json';
import { normalizeChange } from '../src/normalize.js';
import { wireChange } from './fixtures.js';
import { check } from './schema.js';

const field = (f: string, before: string | null, after: string | null, extra: Record<string, unknown> = {}) => ({
  field: f,
  before,
  after,
  ref: null,
  label: f,
  type: 'text',
  currency: null,
  now: null,
  ...extra,
});

/** A change in E2's card shape. */
export const cardChange = (over: Record<string, unknown> = {}) =>
  wireChange({
    actionLabel: 'Refund',
    title: 'Refund $86.40 · Order 10249',
    summary: 'Napkins never arrived',
    whyYou: { code: 'money', params: { required: '1' }, text: 'Refunds move money: one approval is needed.' },
    outOfDate: false,
    runId: null,
    agentWork: null,
    changes: [
      { entity: 'Order', key: '10249', kind: 'Modified', fields: [field('Refunded', '0', '86.4', { type: 'money', currency: 'USD', label: 'Refunded so far' }) as never] },
    ],
    effects: [{ kind: 'email', text: 'Laurence gets $86.40 back (the new Refund)' }],
    ...over,
  });

describe("the card's shape", () => {
  it('samePending: the pending twins, oldest first, and the server line; empty without (ADR 0020 §4)', () => {
    const twins = [{ id: 'a1', createdAtUtc: '2026-12-07T09:00:00Z' }, { id: 'b2', createdAtUtc: '2026-12-09T09:00:00Z' }];
    const samePendingText = { code: 'same-pending', params: { count: '2', date: '7 Dec', link: '2 cards, the oldest from 7 Dec' }, text: 'The same change…' };
    const wire = cardChange({ samePending: twins, samePendingText } as never);
    expect(check(spec, (spec as { components: { schemas: Record<string, unknown> } }).components.schemas.PersonChangeSet as never, wire)).toEqual([]);
    const c = normalizeChange(wire);
    expect(c.samePending).toEqual([{ id: 'a1', createdAt: '2026-12-07T09:00:00Z' }, { id: 'b2', createdAt: '2026-12-09T09:00:00Z' }]);
    expect(c.samePendingText?.text).toBe('The same change…');
    const none = normalizeChange(cardChange());
    expect([none.samePending, none.samePendingText]).toEqual([[], null]);
  });

  it('agentWork: a safe summary in names only; null when no agent proposed it', () => {
    const work = { startedBy: 'chat', startedAtUtc: '2026-12-09T10:00:00Z', steps: 9, tools: ['get', 'refunds_issue'], entitiesRead: ['Order'], refused: true };
    expect(normalizeChange(cardChange({ agentWork: work, runId: 'chat:sam:7f3a' })).agentWork).toEqual({
      startedBy: 'chat',
      startedAt: '2026-12-09T10:00:00Z',
      steps: 9,
      tools: ['get', 'refunds_issue'],
      entitiesRead: ['Order'],
      refused: true,
    });
    expect(normalizeChange(cardChange({ agentWork: { ...work, startedBy: 'mcp', startedAtUtc: null, steps: null } })).agentWork).toMatchObject({ startedAt: null, steps: null });
    expect(normalizeChange(cardChange({ agentWork: null })).agentWork).toBeNull();
    expect(normalizeChange(cardChange()).agentWork).toBeNull();
  });

  it('a decision says whether it was a self-approval in development; one that says nothing was not', () => {
    const d = { approverId: 'dana', approverName: 'Dana', decision: 'Approve', atUtc: '2026-12-09T10:00:00Z', reason: null, askedQuestions: 0 };
    expect(normalizeChange(cardChange({ decisions: [{ ...d, selfApprovalInDevelopment: true }] } as never)).decisions[0]!.selfApprovalInDevelopment).toBe(true);
    expect(normalizeChange(cardChange({ decisions: [d] } as never)).decisions[0]!.selfApprovalInDevelopment).toBe(false);
  });

  it('the fixture is a valid PersonChangeSet (with runId and agentWork)', () => {
    const s = (spec as { components: { schemas: Record<string, object> } }).components.schemas;
    expect(check(spec, s.PersonChangeSet!, cardChange())).toEqual([]);
  });

  it('now: null on every field is not "out of date"; the server says outOfDate', () => {
    const c = normalizeChange(cardChange());
    expect(c.outOfDate).toBe(false);
    expect(c.records[0]!.fields[0]!.now).toBeUndefined();
    expect(c.records[0]!.fields[0]).toMatchObject({ label: 'Refunded so far', type: 'money', currency: 'USD' });
    expect(c).toMatchObject({ actionLabel: 'Refund', title: 'Refund $86.40 · Order 10249', summary: 'Napkins never arrived' });
    expect(c.whyYou).toEqual({ code: 'money', params: { required: '1' }, text: 'Refunds move money: one approval is needed.' });
    expect(c.effects[0]!.text).toBe('Laurence gets $86.40 back (the new Refund)');
  });

  it('a now that differs is shown; outOfDate from the server wins, null falls back to the now values', () => {
    const moved = [{ entity: 'Order', key: '10249', kind: 'Modified', fields: [field('Refunded', '0', '86.4', { now: '20' })] }];
    expect(normalizeChange(cardChange({ changes: moved, outOfDate: true })).records[0]!.fields[0]!.now).toBe('20');
    expect(normalizeChange(cardChange({ changes: moved, outOfDate: true })).outOfDate).toBe(true);
    expect(normalizeChange(cardChange({ changes: moved, outOfDate: false })).outOfDate).toBe(false);
    expect(normalizeChange(cardChange({ changes: moved, outOfDate: null })).outOfDate).toBe(true);
    expect(normalizeChange(cardChange({ outOfDate: true, status: 'Rejected' })).outOfDate).toBe(false);
  });
});

describe('people by name, and what a person may not read (ADR 0016 §11-15)', () => {
  const masked = [{ entity: 'Customer', key: '***', kind: 'Modified', fields: [field('Email', '***', '***', { type: 'masked', now: '***' })] }];
  const named = cardChange({
    authorName: 'Nora',
    authorAgent: null,
    authorAgentId: null,
    author: 'nora',
    decisions: [{ approverId: 'u-17', approverName: 'Priya', decision: 'Approve', atUtc: '2026-12-09T10:01:00Z', reason: null, askedQuestions: 0, selfApprovalInDevelopment: false }],
    changes: masked,
    effects: [{ kind: 'email', text: 'Tell ***: your refund is on its way' }],
  });

  it('the fixtures are valid answers: names, a masked field, an effect as {kind, text}', () => {
    const s = (spec as { components: { schemas: Record<string, object> } }).components.schemas;
    expect(check(spec, s.PersonChangeSet!, named)).toEqual([]);
    expect(check(spec, s.PersonChangeSet!, wireChange())).toEqual([]);
  });

  it('the author and approvers are the names the server gives; the assistant by its display name, its id apart (ADR 0016 §18)', () => {
    const c = normalizeChange(named);
    expect(c.author).toEqual({ raw: 'nora', person: 'Nora', via: null, viaId: null });
    expect(c.decisions[0]).toMatchObject({ by: 'Priya', byId: 'u-17' });
    expect(normalizeChange(wireChange()).author).toEqual({ raw: 'sam via agent:assistant', person: 'Sam', via: 'Northwind Assistant', viaId: 'agent:assistant' });
    // A server before §18 sent the id in authorAgent: the name made from it, never "agent:".
    expect(normalizeChange({ ...wireChange(), authorAgent: 'agent:assistant', authorAgentId: undefined }).author).toMatchObject({ via: 'assistant', viaId: 'agent:assistant' });
    // Without a name (an older server), the id the audit writes.
    const older = { ...wireChange(), authorName: undefined, authorAgent: undefined, authorAgentId: undefined, decisions: [{ approverId: 'marcus', decision: 'Approve', atUtc: '2026-12-09T10:01:00Z', reason: null }] };
    expect(normalizeChange(older).author).toEqual({ raw: 'sam via agent:assistant', person: 'sam', via: 'assistant', viaId: null });
    expect(normalizeChange(older).decisions[0]!.by).toBe('marcus');
  });

  it('an effect is its kind and its text only; a masked field keeps type masked and the server\'s ***', () => {
    const c = normalizeChange(named);
    expect(c.effects).toEqual([{ kind: 'email', text: 'Tell ***: your refund is on its way' }]);
    expect(c.records[0]!.fields[0]).toMatchObject({ type: 'masked', before: '***', after: '***', now: '***' });
  });
});
