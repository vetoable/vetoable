// The shapes the record, audit, run, agents and chat windows read after normalize (the wire types are generated from
// openapi/vetoable.json).
import type { ServerText } from './shapes.js';

// ---- records (E2) ---------------------------------------------------------------------------------------------------

export interface RecordSummary {
  entity: string;
  key: string;
  /** Pending changes on this record that this person may see. */
  waiting: number;
  /** Approved, not applied yet. */
  approved: number;
  /** More open changes than one answer counts (100): the numbers are a floor. */
  capped: boolean;
  lastChangeId: string | null;
  lastChangedAt: string | null;
}

export interface AuditEntry {
  seq: number;
  changeSetId: string;
  /** Proposed, ApprovalAdded, Approved, Rejected, Withdrawn, Applied, Expired, Stale, Failed, Reverted, Reinstated, ApplyRetryScheduled. */
  event: string;
  /** As the audit names them: "priya", "sam via agent:assistant", "vetoable:system". Part of the hash. */
  actor: string;
  /** The person by name ("Sam Ortiz"; "Vetoable" for the system), not part of the hash (ADR 0016 §18). */
  actorName: string;
  /** The agent that acted for them, by display name ("Northwind Assistant"); null when the person acted alone. */
  actorAgent: string | null;
  /** An entry a package wrote, in people's words from the package; null for core events (show the event's words) or when the package is gone (show the event name). */
  sentence: string | null;
  /** For an entry a package wrote: the package's name, so a reader sees who wrote the words; null for core events. */
  package: string | null;
  at: string;
  /** Exactly as stored: what the hash covers. */
  payloadJson: string;
  prevHash: string;
  /** The hash, and the version of the rule it was taken by: 1 or 2 (ADR 0029). */
  hash: string;
  hashVersion: number;
  /**
   * The server's safety net replaced sensitive values in payloadJson for this viewer: the hash is the stored entry's and
   * cannot be recomputed from this entry. Only GET /audit/verify checks it (ADR 0016 §16); the windows never hash entries.
   */
  masked: boolean;
}

export * from './shapes-audit.js'; // the audit log's query and verify answer

// ---- agent runs ---------------------------------------------------------------------------------------------------

/** A run of the built-in agent (one conversation), as a list shows it. */
export interface AgentRunSummary {
  id: string;
  /** The agent's id ("agent:assistant"). */
  agent: string;
  /** The agent's display name ("Northwind Assistant"). */
  agentName: string;
  /** The person it acted for; null when it acted alone. */
  actingFor: string | null;
  /** That person by name ("Sam Ortiz"); null when it acted alone. */
  actingForName: string | null;
  /** Started by a person's message, or by an event of the app. */
  kind: 'chat' | 'trigger' | (string & { readonly __kind?: never });
  startedAt: string;
  updatedAt: string;
  /** How many steps. */
  steps: number;
  /** The last step in a line. */
  lastStep: string | null;
  /** The changes it proposed. */
  proposed: string[];
}

export type AgentRunStepKind = 'message' | 'notice' | 'call' | 'result' | 'refused' | 'proposed';

/**
 * One step, one shape with nulls where a kind has nothing (E2's contract has no oneOf): message (role, text), notice
 * (text), call (name, arguments as JSON text), result (name, result: exactly what the agent got back, byte for byte),
 * refused (a tool's error: text), proposed (changeSetId).
 */
export interface AgentRunStep {
  index: number;
  kind: AgentRunStepKind | (string & { readonly __kind?: never });
  role: 'user' | 'assistant' | null;
  text: string | null;
  name: string | null;
  arguments: string | null;
  result: string | null;
  changeSetId: string | null;
  at: string | null;
  /** The agent got this result capped (result is what it got); the full one is kept in the run record. */
  fullResultStored: boolean;
}

/** One page of a run's steps (up to 50). */
export interface AgentRun {
  run: AgentRunSummary;
  steps: AgentRunStep[];
  next: string | null;
}

export interface AgentRunQuery {
  /** Only the runs that acted for me (always so for someone who is not an operator). */
  mine?: boolean;
  /** "agent:assistant". */
  agent?: string;
  /** The run that proposed this change. */
  changeSet?: string;
  cursor?: string | null;
  limit?: number;
}

// ---- agents -------------------------------------------------------------------------------------------------------

/** An agent's profile: the most it may do. Administrators only. */
export interface AgentProfile {
  /** The agent ("agent:assistant"); "*" for the default profile every agent gets when none is declared. */
  id: string;
  /** Its display name ("Northwind Assistant"). */
  name: string;
  /** Actions it may propose, at most. */
  actions: string[];
  /** Entities it may read, at most; null: every entity the person it acts for may read. */
  entities: string[] | null;
  source: 'declared' | 'default' | (string & { readonly __source?: never });
}

export interface AgentModelField {
  name: string;
  description: string | null;
  /** Its values reach the agent as ***. */
  sensitive: boolean;
  readOnly: boolean;
}

export interface AgentModelEntity {
  name: string;
  description: string | null;
  readOnly: boolean;
  fields: AgentModelField[];
  /** Entities it is related to. */
  links: string[];
}

export interface AgentCanPropose {
  action: string;
  label: string;
  /** Declared; null: decided per change by the app's approval policy. */
  approvals: number | null;
}

export interface AgentNotVisible {
  /** "Invoice", "credit.raise", "Customer.Email". */
  name: string;
  kind: 'entity' | 'field' | 'action' | (string & { readonly __kind?: never });
  reason: ServerText;
}

/** What an agent sees acting for a person (GET /agents/{id}/view?for=): its own view and its tools' answers, never retold. */
export interface AgentView {
  agent: string;
  /** The agent's display name. */
  agentName: string;
  /** default: the view of "*", the profile every agent without its own gets. */
  profile: 'declared' | 'default' | (string & { readonly __profile?: never });
  /** The person it acts for in this view ("me" resolved). */
  actingFor: string;
  /** That person by name. */
  actingForName: string;
  modelHash: string;
  /** The profile: the most it could ever do, whoever it acts for. entities null: every entity the person may read. */
  ceiling: { actions: string[]; entities: string[] | null };
  /** The tools it gets. */
  tools: string[];
  entities: AgentModelEntity[];
  canPropose: AgentCanPropose[];
  notVisible: AgentNotVisible[];
  /** The tools' own answers, byte for byte: describe_model, and describe_entity by entity. */
  raw: { describeModel: string; describeEntity: Record<string, string> };
}

// ---- chat ---------------------------------------------------------------------------------------------------------

/** A conversation with the built-in agent: the server chose its audience and agent from who signed in, for good. */
export interface Conversation {
  /** Not guessable; bound to the person who started it (anyone else: 404). */
  id: string;
  audience: 'staff' | 'customer' | (string & { readonly __audience?: never });
  agent: string;
  createdAt: string;
}

export type ChatPartKind = 'text' | 'change-ref' | 'step' | 'refused' | 'notice' | 'request-status';

/**
 * A typed part of a message, one shape with nulls (E2's contract has no oneOf). The server projects them per audience: a
 * customer never receives step or change-ref (design §19), and a window renders only the kinds it registers.
 * text: text · change-ref: changeSetId · step: name, summary (the entity it was about, a name) · refused: name, text (the
 * rule's words) · notice: text · request-status: requestId, status.
 */
export interface ChatPart {
  kind: ChatPartKind | (string & { readonly __kind?: never });
  text: string | null;
  changeSetId: string | null;
  name: string | null;
  summary: string | null;
  requestId: string | null;
  status: string | null;
}

export interface ChatMessage {
  id: string;
  role: 'me' | 'assistant';
  at: string | null;
  parts: ChatPart[];
  /** The id the client sent it with: a retry of a send is the same message. */
  clientMessageId: string | null;
}

// ---- the review record (ADR 0024 step 1) --------------------------------------------------------------------------

/** Why someone rejected a suggestion, only for suggestions this person may see. */
export interface ReviewReason {
  changeSetId: string;
  at: string;
  reason: string;
  by: string;
  title: string;
}

/** What people decided about one assistant's suggestions of one action. */
export interface ReviewRow {
  agent: string;
  agentName: string;
  action: string;
  actionLabel: string;
  suggested: number;
  /** Suggestions with an outcome; the ones still waiting are not decided. */
  decided: number;
  applied: number;
  rejected: number;
  withdrawn: number;
  expired: number;
  failed: number;
  takenBack: number;
  redone: number;
  waiting: number;
  /** applied / decided, 0 to 1; null when nothing is decided. Show a percentage only from minDecided. */
  rightFirstTime: number | null;
  reasons: ReviewReason[];
  moreReasons: boolean;
}

export interface ReviewRecord {
  from: string;
  to: string;
  /** Under this many decided suggestions show the count, not a percentage. */
  minDecided: number;
  items: ReviewRow[];
}

// ---- the settings in force (ADR 0030 step 1) ----------------------------------------------------------------------

/** Where a setting's value comes from; a later server may send one this version does not know (shown as sent). */
export type SettingsSource = 'code' | 'attribute' | 'vetoable.json' | 'appsettings' | 'policy' | 'default' | 'fixed';

/** One setting in force. Read-only: nothing in it can be edited. */
export interface SettingsItem {
  /** Stable: names the setting. */
  id: string;
  label: string;
  /** The value in plain words; for a list, what the list is. */
  value: string;
  source: SettingsSource | (string & { readonly __source?: never });
  /** Changing it could let something be applied with less approval or be seen more widely. */
  protects: boolean;
  /** The entries of a list, at most 20; null when the value is not a list. */
  values: string[] | null;
  /** How many entries were left out of values. */
  more: number;
}

/** The settings of one thing inside a group: an action, an entity, an agent profile, a console. */
export interface SettingsSection {
  id: string;
  title: string;
  items: SettingsItem[];
}

export interface SettingsGroup {
  id: string;
  title: string;
  about: string;
  items: SettingsItem[];
  sections: SettingsSection[];
}

/** What a startup check found. */
export interface SettingsAttention {
  kind: 'warning' | 'advice' | 'note';
  text: string;
}

export interface Settings {
  /** A startup check left a warning. */
  degraded: boolean;
  /** Needs attention: warnings first, then advice, then notes. */
  attention: SettingsAttention[];
  groups: SettingsGroup[];
}

export interface ReviewRecordQuery {
  agent?: string;
  action?: string;
  /** ISO 8601; default 30 days before `to`. */
  from?: string;
  to?: string;
}
