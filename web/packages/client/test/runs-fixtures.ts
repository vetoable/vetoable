// Answers of the agent-run endpoints in the spec's wire shapes (the tests check them against openapi/vetoable.json).
import { ID } from './fixtures.js';

export const RUN = 'chat:sam:7f3a';

export const runSummary = (over: Record<string, unknown> = {}) => ({
  id: RUN,
  agent: 'agent:assistant',
  agentName: 'Northwind Assistant',
  actingFor: 'sam',
  actingForName: 'Sam Ortiz',
  kind: 'chat',
  startedAtUtc: '2026-12-09T10:00:00Z',
  updatedAtUtc: '2026-12-09T10:00:09Z',
  steps: 7,
  lastStep: 'Proposed a refund of $86.40',
  proposed: [ID],
  ...over,
});

export const step = (index: number, kind: string, over: Record<string, unknown>) => ({
  index,
  kind,
  role: null,
  text: null,
  name: null,
  arguments: null,
  result: null,
  changeSetId: null,
  atUtc: `2026-12-09T10:00:0${index}Z`,
  fullResultStored: false,
  ...over,
});

/** What the agent got back from a tool, byte for byte: odd spacing and key order on purpose. */
export const RAW_RESULT = '{"order":10249,  "total":612.30,"refunded":0,"customer":{"name":"***"}}';

export const runSteps = () => [
  step(0, 'message', { role: 'user', text: 'The napkins never arrived on order 10249, please refund them.' }),
  step(1, 'call', { name: 'describe_entity', arguments: '{"entity":"Order","key":"10249"}' }),
  step(2, 'result', { name: 'describe_entity', result: RAW_RESULT, fullResultStored: true }),
  step(3, 'call', { name: 'propose_change', arguments: '{"action":"refunds.issue","arguments":{"orderId":10249,"amount":86.4}}' }),
  step(4, 'proposed', { changeSetId: ID }),
  step(5, 'refused', { text: 'refunds.issue: an agent may not approve its own change.' }),
  step(6, 'notice', { text: 'Waiting for approval.' }),
  step(7, 'message', { role: 'assistant', text: 'I asked for a refund of $86.40; Priya will look at it.' }),
];

export const agentRun = (next: string | null = null, steps: unknown[] = runSteps()) => ({ run: runSummary(), steps, next });
