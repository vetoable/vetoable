// The settings as the server sends them (GET /settings, ADR 0030), for the client's and the window's tests.
export const settingsItem = (over: Record<string, unknown> = {}) => ({
  id: 'approvals.selfApproval', label: 'The author may decide on their own suggestion', value: 'No', source: 'default', protects: true, values: null, more: 0,
  ...over,
});

export const settingsGroup = (over: Record<string, unknown> = {}) => ({
  id: 'approvals', title: 'Who approves', about: 'Who may approve a suggestion, how many approvals each action needs and how long it waits.',
  items: [
    settingsItem({ id: 'approvals.approvers', label: 'Who may approve', value: 'The people on the list Vetoable:Approvers', source: 'appsettings', values: ['marcus', 'nora'] }),
    settingsItem(),
    settingsItem({ id: 'approvals.autoApply', label: 'A suggestion is applied as soon as the last approval arrives', value: 'Yes', protects: false }),
  ],
  sections: [
    {
      id: 'action:refunds.issue', title: 'Refund',
      items: [
        settingsItem({ id: 'action:refunds.issue.approvals', label: 'Approvals needed', value: '2', source: 'attribute' }),
        settingsItem({ id: 'action:refunds.issue.kind', label: 'Kind of action', value: 'Money', source: 'attribute' }),
        settingsItem({ id: 'action:refunds.issue.expiry', label: 'Expires when nobody decides within', value: '7 days' }),
      ],
    },
    {
      id: 'action:orders.hold', title: 'Place an order on hold',
      items: [settingsItem({ id: 'action:orders.hold.approvals', label: 'Approvals needed', value: '1' })],
    },
  ],
  ...over,
});

const plain = (id: string, title: string, items: unknown[]) => settingsGroup({ id, title, about: `About ${title.toLowerCase()}.`, items, sections: [] });

export const settings = (over: Record<string, unknown> = {}) => ({
  degraded: true,
  attention: [
    { kind: 'warning', text: 'Staff endpoints accept any signed-in user. If your site has customer accounts, define the `vetoable:staff` policy or mark customers with `vetoable_kind=customer`.' },
    { kind: 'advice', text: 'ShopDb has SaveChanges interceptors: StampInterceptor.' },
    { kind: 'note', text: 'vetoable.json given in code.' },
  ],
  groups: [
    settingsGroup(),
    plain('visibility', 'Who can see what', [
      settingsItem({ id: 'visibility.sensitiveReaders', label: 'Who may read sensitive values (everyone else sees ***)', value: 'The people on the list Vetoable:SensitiveReaders', source: 'appsettings',
        values: Array.from({ length: 20 }, (_, i) => `reader${String(i + 1).padStart(2, '0')}`), more: 5 }),
      settingsItem({ id: 'visibility.staff', label: 'Who counts as staff', value: 'Decided by the app\'s policy vetoable:staff', source: 'policy' }),
    ]),
    plain('agents', 'Agents', [settingsItem({ id: 'agents.run.toolCalls', label: 'One run: tool calls, at most', value: '40', protects: false })]),
    plain('cards', 'Data shown on cards', [settingsItem({ id: 'cards.currency', label: 'Money is shown in', value: 'USD', source: 'code', protects: false })]),
    plain('guards', 'Guards', [settingsItem({ id: 'guards.httpRead.json', label: 'Other systems an action may read from while it runs', value: 'Reading only (GET, HEAD), from these hosts', source: 'vetoable.json', values: ['fx.example.com'] })]),
    plain('background', 'Background work', [settingsItem({ id: 'background.on', label: 'Background work', value: 'Off (AddVetoableBackground is not registered): effects are not sent and nothing expires on its own', protects: false })]),
    plain('console', 'Console and API', [settingsItem({ id: 'console.apiVersion', label: 'The API\'s version', value: '0.1.0', source: 'fixed', protects: false })]),
    plain('versions', 'Versions', [settingsItem({ id: 'versions.schema', label: 'Vetoable\'s tables', value: 'Version 8', source: 'fixed', protects: false })]),
  ],
  ...over,
});
