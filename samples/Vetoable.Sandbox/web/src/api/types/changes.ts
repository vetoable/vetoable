// A change as people see it, and as the agent sees it.
import type { ChangeStatus, PersonId } from './shop';

export type FieldKind = 'money' | 'text' | 'status' | 'masked';

export interface FieldChange {
  field: string;
  label: string;
  kind: FieldKind;
  before: string | number | null;
  after: string | number | null;
  /** Only on a waiting change whose data moved since it was proposed: the value now. */
  now?: string | number | null;
}

export interface RecordChange {
  entity: string;
  key: string | null;
  label: string;
  isNew: boolean;
  fields: FieldChange[];
}

export interface PlannedEmail {
  kind: 'email';
  /** The address (people only; the agent never gets it). */
  to: string;
  /** The recipient's name, e.g. "Laurence Lebihan". */
  name: string;
  subject: string;
  preview: string;
}

export interface Approver {
  id: PersonId;
  name: string;
  role: string;
}

export interface Decision {
  by: PersonId | string;
  name: string;
  at: string;
  reason: string | null;
}

/** What one sandbox person may do with this change, as the library says. */
export interface PersonCan {
  id: PersonId;
  canApprove: boolean;
  canWithdraw: boolean;
  canRevert: boolean;
}

export interface ChangeSet {
  id: string;
  /** "Refund $49.90 · order 10249" */
  title: string;
  status: ChangeStatus;
  required: number;
  approvals: Decision[];
  /** Everyone who may approve this change (not only the ones still needed). */
  approvers: Approver[];
  /** name is the person ("Priya Raman"); viaAssistant says the assistant asked for them. */
  author: { id: PersonId; name: string; viaAssistant: boolean };
  proposedAt: string;
  orderId: number | null;
  records: RecordChange[];
  effects: PlannedEmail[];
  reason: string | null;
  rejectedBy: Decision | null;
  takesBack: string | null;
  takenBackBy: string | null;
  /** "Refund" */
  action: string;
  libraryStatus: string;
  /** Why this many approvals, in the screen's words. */
  whyYou: string;
  people: PersonCan[];
  version: number;
  /** On a stream event: the CloudEvent type that moved it. */
  event: string | null;
  /** The item a refund is for, by name ("Linen napkins"); null for a refund on the whole order. */
  item: string | null;
  /** Waiting, but the data it changes moved: approving it would apply nothing. Not something to approve (QA N2). */
  outOfDate: boolean;
  /** Applied, and nobody is offered Take back: why, in plain words (QA M1). */
  noTakeBack: string | null;
}

/** What the agent receives about the same change (its vetoable_changeset_status tool). */
export interface AgentChangeSetView {
  id: string;
  title: string;
  status: ChangeStatus;
  records: RecordChange[];
  /** Effect kinds only, e.g. ["email"] – never the recipient. */
  effects: string[];
  note: string | null;
  /** The tool's answer, byte for byte. Render as text. */
  raw: string;
}
