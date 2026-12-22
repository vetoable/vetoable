// The review record as the server sends it (GET /review-record), for the client's and the window's tests.
export const reviewRow = (over: Record<string, unknown> = {}) => ({
  agent: 'agent:assistant', agentName: 'Northwind Assistant', action: 'orders.hold', actionLabel: 'Place an order on hold',
  suggested: 14, decided: 12, applied: 9, rejected: 2, withdrawn: 0, expired: 0, failed: 0, takenBack: 1, redone: 1, waiting: 2,
  rightFirstTime: 0.75, moreReasons: false,
  reasons: [
    { changeSetId: '33333333-3333-4333-8333-333333333333', atUtc: '2026-12-12T10:00:00Z', reason: 'Too early, the customer paid today', by: 'Priya', title: 'Hold · Order 10249' },
    { changeSetId: '44444444-4444-4444-8444-444444444444', atUtc: '2026-12-02T10:00:00Z', reason: 'Not this customer', by: 'Marcus', title: 'Hold · Order 10201' },
  ],
  ...over,
});

export const review = (items: unknown[] = [reviewRow()], over: Record<string, unknown> = {}) => ({
  fromUtc: '2026-11-18T10:00:00Z', toUtc: '2026-12-18T10:00:00Z', minDecided: 10, items, ...over,
});
