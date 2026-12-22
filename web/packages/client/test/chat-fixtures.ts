// Answers of the chat and meta endpoints in the spec's wire shapes (the tests check them against openapi/vetoable.json).
import { ID } from './fixtures.js';

export const CONV = 'c_8f2d61b0a7e44c3e';

export const conversation = (over: Record<string, unknown> = {}) => ({ id: CONV, audience: 'staff', agent: 'agent:assistant', createdAtUtc: '2026-12-09T10:00:00Z', isTrial: false, ...over });

export const part = (kind: string, over: Record<string, unknown> = {}) => ({
  kind,
  text: null,
  changeSetId: null,
  name: null,
  summary: null,
  requestId: null,
  status: null,
  ...over,
});

export const message = (id: string, role: 'me' | 'assistant', parts: unknown[], over: Record<string, unknown> = {}) => ({
  id,
  role,
  atUtc: '2026-12-09T10:00:05Z',
  parts,
  clientMessageId: null,
  ...over,
});

/** A turn: the person's message and the agent's answer, with a step and the change it asked for. */
export const turn = (text: string, clientMessageId: string) => ({
  messages: [
    message(`m-${clientMessageId}`, 'me', [part('text', { text })], { clientMessageId }),
    message(`a-${clientMessageId}`, 'assistant', [
      part('step', { name: 'get', summary: 'Order' }),
      part('text', { text: 'I asked for a refund of $86.40.\nPriya will look at it.' }),
      part('change-ref', { changeSetId: ID }),
      part('notice', { text: 'Refunds need one approval.' }),
    ]),
  ],
});

export const meta = (over: Record<string, unknown> = {}) => ({
  apiVersion: '0.1.0',
  me: { id: 'sam', name: 'Sam Ortiz', kind: 'person', staff: true },
  features: { changes: true, chat: true, events: false },
  can: { readAudit: false, viewAgentRuns: false, administer: false, viewReviewRecord: false, viewSettings: false, rights: {} },
  seam: 1,
  seamLevel: 1,
  packages: [],
  extensions: [],
  ...over,
});
