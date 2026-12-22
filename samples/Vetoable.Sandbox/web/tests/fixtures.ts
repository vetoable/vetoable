import type { AgentChangeSetView, ChangeSet } from '../src/api/types';
import { normalizeAgentView, normalizeChangeSet } from '../src/api/normalize';

/** A change card exactly as the sandbox host sends it (wire JSON), then normalized like the client does. */
export const wireCard = {
  id: '6f1c2a90-3b1e-4c0a-9f4e-0b7d2c1e5a11',
  title: 'Refund $49.90 · order 10249',
  status: 'waiting',
  required: 1,
  approvals: [],
  approvers: [
    { id: 'nora', name: 'Nora Lind', role: 'Store manager' },
    { id: 'marcus', name: 'Marcus Bell', role: 'Operations lead' },
  ],
  author: { id: 'priya', name: 'Northwind Assistant for Priya Raman', viaAssistant: true },
  proposedAt: '2026-12-08T21:41:18Z',
  orderId: 10249,
  records: [
    {
      entity: 'Order', key: '10249', label: 'Order 10249', isNew: false,
      fields: [
        { field: 'Refunded', label: 'Refunded', kind: 'money', before: 0, after: 49.9 },
        { field: 'Status', label: 'Status', kind: 'status', before: 'Shipped', after: 'Partly refunded' },
      ],
    },
    {
      entity: 'Refund', key: null, label: 'Refund (new)', isNew: true,
      fields: [
        { field: 'Amount', label: 'Amount', kind: 'money', before: null, after: 49.9 },
        { field: 'Reason', label: 'Reason', kind: 'text', before: null, after: 'The vase arrived broken. I want my money back.' },
      ],
    },
  ],
  effects: [{ kind: 'email', to: 'laurence.lebihan@bon-app.example', name: 'Laurence Lebihan', subject: 'Your refund for order 10249', preview: 'Your refund of $49.90 for order 10249 is on its way.' }],
  reason: null,
  rejectedBy: null,
  takesBack: null,
  takenBackBy: null,
  action: 'Refund',
  libraryStatus: 'Pending',
  whyYou: 'Refunds up to $500 need one approval.',
  people: [
    { id: 'priya', canApprove: false, canWithdraw: true, canRevert: false },
    { id: 'nora', canApprove: true, canWithdraw: false, canRevert: false },
    { id: 'marcus', canApprove: true, canWithdraw: false, canRevert: false },
  ],
  version: 1,
};

export function refundChange(over: Partial<ChangeSet> = {}): ChangeSet {
  return { ...normalizeChangeSet(wireCard), ...over };
}

export function agentView(): AgentChangeSetView {
  return normalizeAgentView({
    id: wireCard.id,
    title: 'Refund $49.90 · order 10249',
    status: 'waiting',
    records: [
      {
        entity: 'Order', key: '10249', label: 'Order 10249', isNew: false,
        fields: [
          { field: 'Refunded', label: 'Refunded', kind: 'money', before: 0, after: 49.9 },
          { field: 'ContactName', label: 'Contact name', kind: 'masked', before: '***', after: '***' },
        ],
      },
    ],
    effects: ['email'],
    note: 'Waiting for human approval. You cannot approve it.',
    raw: '{"changeSetId":"6f1c2a90","status":"Pending","diff":{"effectKinds":["email"]}}',
  });
}

/**
 * The visitor's own scene 1, done through the API as the chat does it: the story complaint sent and proposed. Tests that open
 * a later scene with ?scene=N do this first: a link only opens a view, it never files or approves (QA T1).
 */
export async function storyProposed(api: import('../src/api/types').SandboxApi): Promise<void> {
  const { STORY_COMPLAINT } = await import('../src/copy');
  await api.createSession();
  await api.chat(10249, STORY_COMPLAINT);
  for (let i = 0; i < 200; i++) {
    if ((await api.getState()).changesets.length > 0) return;
    await new Promise((r) => setTimeout(r, 20));
  }
  throw new Error('the story refund was not proposed');
}

/** All text under a node, the library windows' shadow roots included (they render in shadow DOM). */
export function deepText(node: Node | null | undefined): string {
  if (!node) return '';
  let s = node.nodeType === Node.TEXT_NODE ? (node.textContent ?? '') : '';
  if (node instanceof Element && node.shadowRoot) s += deepText(node.shadowRoot);
  for (const c of Array.from(node.childNodes)) s += deepText(c);
  return s;
}
