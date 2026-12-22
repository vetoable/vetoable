// Answers of the agents endpoints in the spec's wire shapes (the tests check them against openapi/vetoable.json).

export const profiles = () => ({
  items: [
    { id: 'agent:assistant', name: 'Northwind Assistant', actions: ['refunds.issue'], entities: ['Order', 'Customer', 'Refund', 'Complaint'], source: 'declared' },
    { id: '*', name: 'Any other agent', actions: [], entities: null, source: 'default' },
  ],
});

/** The tools' answers, byte for byte: odd spacing and a trailing newline on purpose. */
export const DESCRIBE_MODEL = '{"entities":["Order","Customer"],  "actions":["refunds.issue"]}\n';
export const DESCRIBE_ORDER = '{"name":"Order","fields":[{"name":"Refunded","description":"Refunded so far, never more than Total"}]}';

export const agentSees = (over: Record<string, unknown> = {}) => ({
  agent: 'agent:assistant',
  agentName: 'Northwind Assistant',
  profile: 'declared',
  actingFor: 'sam',
  actingForName: 'Sam Ortiz',
  modelHash: 'b3f1c9a04e7d22aa',
  ceiling: { actions: ['refunds.issue'], entities: ['Order', 'Customer', 'Refund', 'Complaint'] },
  tools: ['describe_model', 'describe_entity', 'query', 'propose_change'],
  entities: [
    {
      name: 'Order',
      description: null,
      readOnly: false,
      fields: [
        { name: 'Refunded', description: 'Refunded so far, never more than Total', sensitive: false, readOnly: false },
        { name: 'Total', description: null, sensitive: false, readOnly: true },
      ],
      links: ['Customer'],
    },
    {
      name: 'Customer',
      description: 'A company that buys from us',
      readOnly: true,
      fields: [{ name: 'Email', description: null, sensitive: true, readOnly: true }],
      links: [],
    },
  ],
  canPropose: [
    { action: 'refunds.issue', label: 'Refund', approvals: null },
    { action: 'notes.add', label: 'Add a note', approvals: 1 },
  ],
  notVisible: [
    { name: 'Invoice', kind: 'entity', reason: { code: 'not-in-profile', params: {}, text: 'Its profile does not include Invoice.' } },
    { name: 'credit.raise', kind: 'action', reason: { code: 'not-in-profile', params: {}, text: 'Its profile does not include this action.' } },
    { name: 'Customer.Email', kind: 'field', reason: { code: 'masked', params: { field: 'Email' }, text: 'Sensitive: it gets ***.' } },
  ],
  raw: { describeModel: DESCRIBE_MODEL, describeEntity: { Order: DESCRIBE_ORDER, Customer: '{"name":"Customer"}' } },
  ...over,
});
