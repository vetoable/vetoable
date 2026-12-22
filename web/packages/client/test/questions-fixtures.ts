// Answers of the questions endpoints in the spec's wire shapes (the contract test checks them against openapi/vetoable.json).
export const turn = (over: Record<string, unknown> = {}) => ({
  id: '5b1f0f0e-52a2-4d07-8a0e-0c1c5d2b9a01',
  seq: 1,
  askedBy: 'nora',
  askedByName: 'Nora',
  askedAtUtc: '2026-12-14T09:58:00Z',
  statusAtAsk: 'Pending',
  text: 'Why 100 and not 150?',
  answer: {
    text: 'The refund is for 100 because the order shipped 100 units. See What will change above.',
    facts: [
      { tool: 'query', entity: 'CatalogItem', key: '99', field: 'AvailableStock', value: '100' },
      { tool: 'get', entity: 'Order', key: '10249', field: null, value: null },
    ],
  },
  answerState: 'answered',
  ...over,
});

export const questionPage = (items: unknown[] = [turn()], next: string | null = null) => ({ items, next });
