// The shapes the windows work with. Wire shapes come from openapi/vetoable.json (./generated/openapi.ts); every answer
// passes through ./normalize.ts into these, so a renamed field on the server means touching normalize.ts only.
import type { components } from './generated/openapi.js';
import type { FieldType, ServerText } from './shapes.js';

export type Schemas = components['schemas'];
export type PersonChangeSetWire = Schemas['PersonChangeSet'];
export type ChangeSetPageWire = Schemas['ChangeSetPage'];
export type ServerStatus = PersonChangeSetWire['status'];
export type ProblemCodeWire = Schemas['VetoableProblem']['code'];
export type ChangesView = 'all' | 'waiting-for-me' | 'mine';

/**
 * Status words people read (no version-control words): a change is proposed, waits, is approved, applied, goes stale, is
 * rejected, withdrawn or taken back; it may also expire or fail. An unknown server word is kept as it came.
 */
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
export type StatusWord = KnownStatus | (string & { readonly __word?: never });

export type FieldValue = string | null;

export interface FieldChange {
  field: string;
  before: FieldValue;
  after: FieldValue;
  /** The entity a "+n" in after refers to: a row the same change creates. */
  ref: string | null;
  /** Only on a waiting change whose data moved since it was proposed: the value now (undefined = not sent). */
  now?: FieldValue;
  /** For people; null: show the field's name. */
  label: string | null;
  /** null: unknown, show the value as it came. */
  type: FieldType | null;
  currency: string | null;
  /** A package marked this field technical (ADR 0026 point 21): fold it by default, openable. */
  technical: boolean;
}

export interface RecordChange {
  entity: string;
  /** The entity in people's words ("Order line"); null when the server does not send it (then the entity's name). */
  entityLabel: string | null;
  key: string;
  /** The record's name for people ("Adventurer GPS Watch"), the server's displayName; null when it has none. */
  displayName: string | null;
  kind: 'added' | 'modified' | 'deleted';
  fields: FieldChange[];
  /** A row inserted into an event-log or outbox table, in one line ("Will notify: ProductPriceChanged", ADR 0021 §2); else null. */
  notice: string | null;
  /** With a notice: the event's payload for a disclosure, already through the server's safety net; else null. */
  payload: string | null;
  /** Only the app's own change time or person changed, and it stays set (ADR 0028 §3): the card folds such rows into one line per entity. */
  stampedOnly: boolean;
  /** The row belongs to an entity its package marked technical (ADR 0026 point 28): folded like a stamped-only row, with its own count line. */
  technical: boolean;
}

/** A planned effect as people get it (ADR 0016 §12-14): its kind and the server's text; the payload is never sent. */
export interface PlannedEffect {
  kind: string;
  /** For people, written by the server: field references filled in or ***, a new row as "the new Refund". */
  text: string;
}

export interface Decision {
  /** The approver by name ("Priya"), as the server names people; else the id. */
  by: string;
  byId: string;
  decision: 'approve' | 'reject';
  at: string;
  reason: string | null;
  /** Questions this person asked about the change before deciding: "Nora approved · asked 2 questions" (ADR 0023). */
  askedQuestions: number;
  /** The author decided on their own suggestion through the server's development switch (ADR 0029): the card says so. */
  selfApprovalInDevelopment: boolean;
}

/** Who asked: "sam" or "sam via agent:assistant" → person sam, through assistant "assistant". */
export interface Author {
  /** As the audit names them. */
  raw: string;
  /** By name on a change ("Sam", authorName); in the audit, the id as it is written there. */
  person: string;
  /** The assistant that asked for the person, by its display name ("Northwind Assistant"); null when the person asked. */
  via: string | null;
  /** The same assistant's id ("agent:assistant"); null when the person asked or the server did not say. */
  viaId: string | null;
}

/** What this person may do now, exactly as the server said for this version (U1). Never computed on the client. */
export interface Can {
  approve: boolean;
  withdraw: boolean;
  apply: boolean;
  revert: boolean;
}

/** A change as one person sees it. */
export interface Change {
  id: string;
  version: number;
  /**
   * own: the change's own answer (GET by id, a decision, a proposal) - effect texts, the summary, outOfDate and the "now"
   * values are read there. list: an item of a list or a record's history, which carries none of them (ADR 0016 §14).
   */
  detail: 'own' | 'list';
  action: string;
  /** The action in people's words ("Refund"), when the server sends it. */
  actionLabel: string | null;
  /** Written by the server when it sends one; the window draws its own title otherwise. */
  title: string | null;
  /** The line that tells it from a similar change, when the server sends one. */
  summary: string | null;
  status: StatusWord;
  /** As the server said it ("Pending"). */
  serverStatus: string;
  author: Author;
  initiator: string;
  requiredApprovals: number;
  approvals: number;
  decisions: Decision[];
  reason: string | null;
  records: RecordChange[];
  /** Some of the change touches data this person may not read. */
  hasHiddenChanges: boolean;
  effects: PlannedEffect[];
  revertOf: string | null;
  createdAt: string;
  expiresAt: string;
  can: Can;
  /**
   * Take back would really be proposed now: the right (can.revert) and a way back (ADR 0016 §18). Show Take back only for
   * this; with the right but no way back, noTakeBack says why in people's words.
   */
  canTakeBack: boolean;
  noTakeBack: ServerText | null;
  /** A trial suggestion (ADR 0026): made to try; its approvals record a verdict only and nothing is applied. */
  /** The added instructions the assistant's run used (ADR 0026): source, id, version - never the text. */
  instructions: { source: string; id: string; version: number }[];
  isTrial: boolean;
  /** "Trial: nothing will be applied" on a trial suggestion, in the server's words; null otherwise. */
  trialNote: ServerText | null;
  /**
   * What the system decided and why (data-changed, expired, refused, ...), never a person's reason (ADR 0016 §19). What
   * people typed is on decisions[].reason.
   */
  statusReason: ServerText | null;
  /** Waiting, but the data moved since it was proposed (the server says so, or a field carries a "now" value). */
  outOfDate: boolean;
  /** "Effects will not be sent: background delivery is off." when nobody delivers them (ADR 0021 §3); else null. */
  deliveryNote: string | null;
  whyYou: ServerText | null;
  runId: string | null;
  /** How the assistant got here, in names only (never values or keys); null when no agent proposed it. */
  agentWork: AgentWork | null;
  /**
   * Other pending changes by the same author with the same diff, oldest first, only those this person may see (ADR 0020
   * §4): approving more than one applies it more than once. samePendingText says so in people's words.
   */
  samePending: SamePending[];
  samePendingText: ServerText | null;
  /**
   * Who may approve it, by name - only when the server can say (the approvers are a list in its configuration); null
   * otherwise, and then the window says how many more approvals are needed instead.
   */
  approverNames: string[] | null;
  /** The server applies it on its last approval (its AutoApplyOnFinalApproval, ADR 0022); false when it does not. */
  appliesOnApprove: boolean;
  /** This person may ask the assistant about it now (ADR 0023): staff, the feature on, not decided, under the limits. */
  canAsk: boolean;
  /** Questions asked about it so far, by anyone (the thread may hide some answers from this person). */
  questionCount: number;
}

/** A pending twin of a change: the same author, the same diff. */
export interface SamePending {
  id: string;
  createdAt: string;
}

export interface Page<T> {
  items: T[];
  /** The cursor of the next page; null at the end. */
  next: string | null;
}

export interface ListQuery {
  view?: ChangesView;
  /** Server statuses ("Pending", "Approved"); not with waiting-for-me. */
  status?: readonly ServerStatus[];
  cursor?: string | null;
  limit?: number;
}

/** Problem details (RFC 9457) with the library's stable code. */
export interface Problem {
  status: number;
  title: string;
  detail: string | null;
  code: string | null;
  traceId: string | null;
  /** On 412 version-mismatch: the change as the person sees it now. */
  current?: unknown;
}

/** connecting → open; reconnecting after 3 s down; polling when the stream is not there or gave up; offline. */
export type ConnectionState = 'connecting' | 'open' | 'reconnecting' | 'polling' | 'offline';

/** A safe summary of the agent's work behind a change (the server's AgentWork; called origin until ADR 0029). */
export interface AgentWork {
  /** A person's message to the built-in agent, an event of the app, or an agent over MCP. */
  startedBy: 'chat' | 'trigger' | 'mcp' | (string & { readonly __by?: never });
  startedAt: string | null;
  steps: number | null;
  /** The tools it called, each once, in the order first called. */
  tools: string[];
  /** The entities it read that this person may read too. */
  entitiesRead: string[];
  /** Some tool refused it along the way. */
  refused: boolean;
}
