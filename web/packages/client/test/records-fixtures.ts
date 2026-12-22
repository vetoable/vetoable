// Answers of the record and audit endpoints in the spec's wire shapes (the tests check them against openapi/vetoable.json).
import { ID, ID2, wireChange } from './fixtures.js';

export const auditEntry = (seq: number, event: string, over: Record<string, unknown> = {}) => ({
  seq,
  changeSetId: ID,
  event,
  actor: event === 'Proposed' ? 'sam via agent:assistant' : event === 'Applied' ? 'vetoable:system' : 'priya',
  actorName: event === 'Proposed' ? 'Sam Ortiz' : event === 'Applied' ? 'Vetoable' : 'Priya Raman',
  actorAgent: event === 'Proposed' ? 'Northwind Assistant' : null,
  sentence: null,
  package: null,
  atUtc: `2026-12-09T10:0${seq % 10}:00Z`,
  payloadJson: `{"event":"${event}"}`,
  prevHash: seq === 1 ? '' : `h${seq - 1}`,
  hash: `h${seq}aaaaaaaaaaaaaaaaaaaa`,
  hashVersion: 2,
  masked: false,
  ...over,
});

export const summary = (over: Record<string, unknown> = {}) => ({
  entity: 'Order',
  key: '10249',
  waiting: 1,
  approved: 0,
  capped: false,
  lastChangeId: ID,
  lastChangedAtUtc: '2026-12-09T10:00:00Z',
  ...over,
});

export const historyPage = (next: string | null = null) => ({
  items: [
    { change: wireChange(), audit: [auditEntry(1, 'Proposed')] },
    {
      change: wireChange({ id: ID2, status: 'Applied', canApprove: false, version: 3 }),
      audit: [auditEntry(2, 'Proposed', { changeSetId: ID2 }), auditEntry(3, 'Approved', { changeSetId: ID2 }), auditEntry(4, 'Applied', { changeSetId: ID2 })],
    },
  ],
  next,
});

export const verifyOk = (n = 3) => ({ intact: true, checked: n, firstBroken: null, problems: [], entries: Array.from({ length: n }, (_, i) => ({ seq: i + 2, state: 'ok' })) });

export const verifyBroken = () => ({
  intact: false,
  checked: 3,
  firstBroken: 3,
  problems: [{ code: 'entry-changed', changeSetId: ID2, seq: 3, text: 'Entry 3 was changed after it was written.', element: null }],
  entries: [
    { seq: 2, state: 'ok' },
    { seq: 3, state: 'broken' },
    { seq: 4, state: 'unchecked' },
  ],
});

/** The chain is intact, but a stored suggestion is not what its entries recorded (ADR 0029): no entry is broken. */
export const verifyDiffers = () => ({
  intact: false,
  checked: 3,
  firstBroken: null,
  problems: [{ code: 'suggestion-changed', changeSetId: ID2, seq: 2, text: `The stored diff of ${ID2} is not the one that was proposed: its fingerprint is not the one the Proposed entry recorded.`, element: 'diff' }],
  entries: [],
});
