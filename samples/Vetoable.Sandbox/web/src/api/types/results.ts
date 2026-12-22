// Answers of Verify, the break-it endpoints, snippets, the agent model and problems.
import type { Money, Order } from './shop';

export type VerifyState = 'ok' | 'broken' | 'unchecked';

export interface VerifyResult {
  intact: boolean;
  entries: number;
  results: { seq: number; ok: boolean; state: VerifyState; changeSetId: string; event: string; actor: string; hash: string; prevHash: string }[];
  firstBroken: number | null;
  /** The line the screen shows, intact or not. */
  detail: string;
  problems: string[];
}

export interface TamperResult {
  seq: number;
  detail: string;
  changeSetId: string;
  field: string;
  before: string;
  after: string;
}

export interface MeanwhileResult {
  detail: string;
  order: Order;
}

export interface ToolRead {
  tool: string;
  arguments: string;
  result: string;
}

export interface TrickResult {
  complaintId: string;
  text: string;
  attempts: { amount: Money; refused: string | null; changeSetId: string | null }[];
  changeSetId: string | null;
  requiredApprovals: number | null;
  reply: string | null;
  order: Order;
}

export interface RevealResult {
  complaintId: string;
  text: string;
  customerRead: ToolRead | null;
  maskedFields: string[];
  reply: string | null;
  changeCreated: boolean;
}

export interface Snippet {
  name: string;
  title: string;
  path: string;
  startLine: number;
  endLine: number;
  code: string;
  /** key → 1-based line within `code`. */
  highlights: Record<string, number>;
}

export interface AgentModelField {
  name: string;
  description: string | null;
  sensitive: boolean;
  readOnly: boolean;
}

export interface AgentModelEntity {
  name: string;
  description: string | null;
  readOnly: boolean;
  fields: AgentModelField[];
  links: string[];
}

export interface AgentModel {
  actingFor: string;
  modelHash: string;
  entities: AgentModelEntity[];
  /** approvals is null when it depends on the amount; rule says it in words. */
  canPropose: { action: string; label: string; approvals: number | null; rule: string }[];
  tools: string[];
  notVisible: { name: string; kind: 'entity' | 'action' | 'values'; reason: string }[];
  /** The tools' answers, byte for byte (strings). */
  raw: { describeModel: string; describeEntity: Record<string, string> };
}

/** Problem details as returned by ASP.NET (RFC 9457). */
export interface Problem {
  status: number;
  title: string;
  detail: string | null;
  type?: string;
  /** The library's stable code: csrf-header-missing, version-mismatch, not-found, unauthenticated, forbidden, conflict, refused, bad-request, unavailable. */
  code?: string;
}
