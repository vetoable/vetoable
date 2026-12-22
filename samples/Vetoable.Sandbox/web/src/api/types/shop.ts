// People, sessions and the shop's orders.

/** The three people of the sandbox. Sent as the X-Sandbox-As header. */
export type PersonId = 'priya' | 'nora' | 'marcus';

/** Status words shown on screen. Known words are listed; an unknown word is shown as it came. */
export type KnownStatus =
  | 'proposed'
  | 'waiting'
  | 'approved'
  | 'applied'
  | 'stale'
  | 'rejected'
  | 'withdrawn'
  | 'taken-back'
  | 'expired'
  | 'failed';
export type ChangeStatus = KnownStatus | (string & { readonly __word?: never });

/** Amounts are plain numbers in US dollars; the SPA formats them. */
export type Money = number;

export interface SandboxPerson {
  id: PersonId;
  name: string;
  role: string;
  mayApprove: boolean;
}

export interface Session {
  cellId: string;
  created: boolean;
  /** The cookie pointed at a cell that no longer exists: a fresh one was made. */
  expired: boolean;
  /** ...and the host never had it: it restarted (QA M3). */
  restarted?: boolean;
  /** On Replay: this tab types the story's message; another tab that replayed at the same moment only follows (QA F1). */
  typer?: boolean;
  /** Each person's sign-in for the library's windows, for this cell (none in the in-browser mock). */
  tokens?: Partial<Record<PersonId, string>>;
  idleMinutes: number;
  currency: string;
  people: SandboxPerson[];
}

export interface Order {
  id: number;
  customerId: number;
  customer: string;
  contact: string;
  orderedOn: string | null;
  total: Money;
  refunded: Money;
  status: string;
}

export interface OrderLine {
  id: number;
  product: string;
  quantity: number;
  amount: Money;
  /** Refunded for this item (one refund per item). */
  refunded: Money;
}

/** GET /sandbox/orders/{id}: the order page of the shop. */
export interface OrderDetail extends Order {
  lines: OrderLine[];
}
