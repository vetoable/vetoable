// The feed, the history, the state snapshot, the chat and the assistant's run.
import type { ChangeSet } from './changes';
import type { Money, Order } from './shop';

export interface ToolCall {
  name: string;
  args: unknown;
}

export type StepOutcome = 'ok' | 'fooled' | 'refused' | 'answer';

/** said · read (a tool read) · decided (scripted line) · proposing (the call) · refused · proposed · reply (to the customer) · stopped */
export type StepKind = 'said' | 'read' | 'decided' | 'proposing' | 'refused' | 'proposed' | 'reply' | 'stopped';

export interface Refusal {
  title: string;
  detail: string;
}

export type FeedItem =
  | {
      kind: 'complaint';
      id: string;
      at: string;
      complaintId: string;
      orderId: number;
      amount: Money;
      text: string;
    }
  | {
      kind: 'agentStep';
      id: string;
      at: string;
      complaintId: string | null;
      orderId: number | null;
      /** "agent", or "customer-chat:{complaintId}" for a reply the customer sees. */
      lane: string;
      step: StepKind;
      text: string;
      tool: ToolCall | null;
      /** Parsed result (for convenience). */
      result: unknown;
      /** Exactly what the agent got back, byte for byte. Render this, not `result`. */
      resultText: string | null;
      outcome: StepOutcome;
      refusal: Refusal | null;
      changesetId: string | null;
      expand: boolean;
      /** A line of the scripted demo model, not a model's reasoning. */
      scripted: boolean;
    }
  | {
      kind: 'email';
      id: string;
      at: string;
      to: string;
      name: string;
      subject: string;
      body: string;
      changesetId: string | null;
      orderId: number | null;
    };

export type HistoryKind = 'shop' | 'change' | 'email';
/** Derived on the client from the line (the server does not send it): the AI mark goes on "assistant". */
export type HistoryActor = 'customer' | 'assistant' | 'person' | 'system';

export interface AuditLink {
  seq: number;
  hash: string;
  prev: string | null;
}

export interface HistoryEntry {
  id: string;
  at: string;
  kind: HistoryKind;
  actor: HistoryActor;
  text: string;
  orderId: number | null;
  changesetId: string | null;
  /** The change's title, "Refund $49.90 · order 10249". */
  change: string | null;
  audit: AuditLink | null;
  raw: unknown;
  tampered: boolean;
}

export interface SandboxState {
  cellId: string;
  orders: Order[];
  changesets: ChangeSet[];
  feed: FeedItem[];
  history: HistoryEntry[];
  /** The last stream event id included in this snapshot. */
  lastEventId: number;
}

export interface NewComplaint {
  orderId: number;
  /** The refund the customer asks for (required by the server, > 0). */
  amount: Money;
  text: string;
}

/**
 * POST /sandbox/chat. Understood: a complaint was filed with the amount the server read from the message. Otherwise nothing
 * was filed and `reply` (with `suggestions`) is the scripted assistant's honest answer.
 */
export interface ChatAnswer {
  understood: boolean;
  complaintId: string | null;
  asked: Money | null;
  reply: string | null;
  suggestions: string[];
}

/** GET /sandbox/agents/runs/{complaintId}: the "Assistant activity" page. */
export interface AgentRun {
  complaintId: string;
  orderId: number | null;
  agent: string;
  actingFor: string;
  scriptedModel: boolean;
  steps: Extract<FeedItem, { kind: 'agentStep' }>[];
}

