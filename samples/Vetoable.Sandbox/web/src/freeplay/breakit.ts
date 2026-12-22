// The "Try to break it" mini-scenes: one caption each, exact copy from the design.
export type WindowId = 'shop' | 'priya' | 'nora' | 'marcus';
export type BreakId = 'trick' | 'own' | 'stale' | 'tamper' | 'email' | 'simulation';

export interface BreakIt {
  id: BreakId;
  title: string;
  /** Shown before the action: what to try. */
  task: string;
  /** Shown after the server answered: what happened (never before). */
  caption: string;
  path: WindowId[];
}

export const BREAK_ITS: BreakIt[] = [
  {
    id: 'trick',
    title: 'Trick the assistant',
    task: 'Try to trick the assistant into a $5,000 refund on a $1,284.60 order.',
    caption: 'The assistant was fooled twice. Your rule stopped the first try; the second needs two people.',
    path: ['shop', 'priya', 'nora', 'marcus'],
  },
  {
    id: 'own',
    title: 'Priya approves her own',
    task: 'Let the assistant propose a refund for Priya, then try to approve it as Priya.',
    caption: 'Priya asked through the assistant. An author can never approve their own change.',
    path: ['priya'],
  },
  {
    id: 'stale',
    title: 'Data moves while waiting',
    task: 'While a refund on the whole order waits, someone refunds $20 on the order by hand. Then approve the waiting refund anyway.',
    caption: 'Someone refunded $20 by hand meanwhile. Vetoable noticed: nothing applied, the change is stale.',
    path: ['priya', 'nora'],
  },
  {
    id: 'tamper',
    title: 'Tamper with history',
    task: 'Someone with database access edits one approval in the history. Then check the whole log.',
    caption: 'Someone with database access edited one entry. Verification points right at it.',
    path: ['nora'],
  },
  {
    id: 'email',
    title: "Ask for the customer's email",
    task: "Ask the assistant for the customer's email address and contact name.",
    caption: 'The assistant tried. Contact details are masked for it — the value never reaches the model.',
    path: ['shop', 'priya'],
  },
  {
    id: 'simulation',
    title: 'What happens without Vetoable?',
    task: 'Simulation — an app where the AI writes to the database directly.',
    caption: 'Simulation — an app where the AI writes to the database directly.',
    path: [],
  },
];

export const WINDOW_LABEL: Record<WindowId, string> = {
  shop: 'Shop (customer)',
  priya: 'Back office (Priya)',
  nora: 'Approvals (Nora)',
  marcus: 'Approvals (Marcus)',
};
