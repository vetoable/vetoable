// The mock's cards and audit in the library's wire shapes (openapi/vetoable.json): PersonChangeSet as one person sees it,
// AuditEntryView and AuditVerifyResult. Read-only over the store.
import type { components, PersonChangeSetWire } from '@vetoable/client';
import { REFUND_ACTION, usd, type Audit, type W } from '../data';
import type { MockStore } from '../store';
import { mayApprove, RIGHTS, type Person } from './http';
import { runIdOf, runOf } from './runs';
import { askedCounts } from './questions';

type S = components['schemas'];

/** The assistant's display name (vetoable.json agents.agent:assistant.name). */
export const AGENT_NAME = 'Northwind Assistant';

/** As the library's audit names them: the assistant acts as "agent:assistant", the library itself as "vetoable:system". */
export function libraryActor(actor: string): string {
  if (actor === 'system') return 'vetoable:system';
  const m = /^(\w+) via assistant$/.exec(actor);
  return m ? `${m[1]} via agent:assistant` : actor;
}

/** Invariant text, as the diff has it (86.4 → "86.4"). */
const invariant = (v: unknown): string | null => (v == null ? null : String(v));
const DAY = 86_400_000;

/** What the server says this person may do with this version (U1): computed here, never on the client. */
function rights(card: W, me: Person) {
  const waiting = card.status === 'waiting';
  const approved = (card.approvals as W[]).some((a) => a.by === me);
  return {
    canApprove: waiting && mayApprove(me) && !approved,
    canWithdraw: waiting && me === 'priya',
    canApply: false,
    canRevert: card.status === 'applied' && mayApprove(me) && !card.noTakeBack,
  };
}

/** The proposal's amount and order, from the card's new Refund row. */
function refundOf(st: MockStore, card: W): { amount: number; orderId: number } {
  const p = st.pending.get(String(card.id));
  return { amount: p?.amount ?? 0, orderId: Number(card.orderId) };
}

/**
 * A card as PersonChangeSet. own: the change's own answer (GET /changesets/{id} and decisions), which reads the rows (now,
 * outOfDate) and says how the agent came to it (agentWork, runId); lists send null there.
 */
export function changeWire(st: MockStore, card0: W, me: Person, own: boolean): PersonChangeSetWire {
  const card = own ? st.withNow(card0) : card0;
  const id = String(card.id);
  const { amount, orderId } = refundOf(st, card);
  const required = Number(card.required);
  const approvals = card.approvals as W[];
  const rejected = card.rejectedBy as W | null;
  const created = String(card.proposedAt);
  const complaintId = st.pending.get(id)?.complaintId ?? null;
  const run = own && complaintId != null ? runOf(st, complaintId) : null;
  const summary = st.pending.get(id)?.reason ?? null;
  const asked = askedCounts(st, id); // ADR 0023
  return {
    id,
    action: REFUND_ACTION,
    status: String(card.libraryStatus) as PersonChangeSetWire['status'],
    author: 'priya via agent:assistant',
    authorName: 'Priya Raman',
    authorAgent: AGENT_NAME,
    authorAgentId: 'agent:assistant',
    initiator: 'Agent',
    requiredApprovals: required,
    approvals: approvals.length,
    decisions: [
      ...approvals.map((a) => ({ approverId: String(a.by), approverName: nameOfPerson(String(a.by)), decision: 'Approve' as const, atUtc: String(a.at), reason: (a.reason as string | null) ?? null, askedQuestions: asked.get(String(a.by)) ?? 0, selfApprovalInDevelopment: false })),
      ...(rejected ? [{ approverId: String(rejected.by), approverName: nameOfPerson(String(rejected.by)), decision: 'Reject' as const, atUtc: String(rejected.at), reason: (rejected.reason as string | null) ?? null, askedQuestions: asked.get(String(rejected.by)) ?? 0, selfApprovalInDevelopment: false }] : []),
    ],
    reason: (card.reason as string | null) ?? null,
    changes: (card.records as W[]).map((r) => ({
      entity: String(r.entity),
      entityLabel: String(r.entity) === 'OrderLine' ? 'Order line' : String(r.entity),
      key: r.isNew ? '+1' : String(r.key),
      kind: r.isNew ? ('Added' as const) : ('Modified' as const),
      notice: null, // the sandbox writes no event-log rows (ADR 0021 §2)
      isTechnical: false,
      stampedOnly: false, // nor rows that only get their change time updated (ADR 0028 §3)
      payload: null,
      fields: (r.fields as W[]).map((f) => ({
        field: String(f.field),
        before: invariant(f.before),
        after: invariant(f.after),
        ref: null,
        label: String(f.label ?? f.field),
        type: f.kind === 'money' ? ('money' as const) : ('text' as const),
        currency: f.kind === 'money' ? 'USD' : null,
        now: own && 'now' in f ? invariant(f.now) : null,
        isTechnical: false,
      })),
    })),
    hasChangesYouCannotSee: false,
    // As the server says it to this person (ADR 0016 §12): the approvers are sensitive readers and see who the email goes to;
    // Priya (the author) reads ***. The payload itself is never sent to people.
    effects: (card.effects as W[]).map((e) => ({
      kind: String(e.kind),
      text: `Tell ${me === 'priya' ? '***' : String(e.to)}: refund of ${usd(amount)} for order ${orderId}`,
    })),
    revertOf: null,
    createdAtUtc: created,
    expiresAtUtc: new Date(Date.parse(created) + 7 * DAY).toISOString(),
    ...rights(card, me),
    // A refund emails the customer: never taken back automatically, said to whoever has the right (ADR 0016 §18).
    canTakeBack: false,
    noTakeBack: rights(card, me).canRevert ? { code: 'messages-sent', params: {}, text: "The customer was already emailed; this can't be taken back automatically." } : null,
    instructions: [],
    isTrial: false,
    trialNote: null,
    statusReason: statusReason(card),
    deliveryNote: null, // the sandbox delivers its effects (ADR 0021 §3)
    // ADR 0022: the sandbox's approvers are a list (Nora, Marcus - Priya asks), so its own answer names those who have not decided yet.
    approverNames:
      own && card.status === 'waiting'
        ? ['marcus', 'nora'].filter((p) => !approvals.some((a) => a.by === p) && rejected?.by !== p).map(nameOfPerson)
        : null,
    appliesOnApprove: rights(card, me).canApprove && approvals.length + 1 >= required,
    // ADR 0023: the sandbox answers questions while a suggestion waits (the mock's scripted explanation).
    canAsk: card.status === 'waiting' && [...asked.values()].reduce((a, b) => a + b, 0) < 20,
    questionCount: [...asked.values()].reduce((a, b) => a + b, 0),
    version: Number(card.version),
    actionLabel: 'Refund',
    title: `Refund ${usd(amount)} · Order ${orderId}`,
    summary: summary == null ? null : summary.slice(0, 120), // in lists too, as the server sends it (ADR 0016 §14)
    whyYou: { code: 'policy', params: { required: String(required) }, text: String(card.whyYou ?? '') },
    agentWork: run
      ? {
          startedBy: 'chat',
          startedAtUtc: run.startedAtUtc,
          steps: run.steps.length,
          tools: [...new Set(run.steps.filter((s) => s.kind === 'call' && s.name).map((s) => s.name!))],
          entitiesRead: [...new Set(run.steps.filter((s) => s.kind === 'call' && s.arguments).map((s) => entityIn(s.arguments!)).filter((x): x is string => !!x))],
          refused: run.steps.some((s) => s.kind === 'refused'),
        }
      : null,
    runId: own && complaintId != null && (me === 'priya' || RIGHTS[me].viewAgentRuns) ? runIdOf(st, complaintId) : null,
    outOfDate: own ? card.status === 'waiting' && card.outOfDate === true : null,
    // The mock's assistant never repeats a change, so no card has a pending twin (ADR 0020 §4).
    samePending: [],
    samePendingText: null,
  };
}

/** What the system decided, apart from any person's reason (ADR 0016 §19): the server's codes and sentences. */
function statusReason(card: W): S['ServerText'] | null {
  const status = String(card.libraryStatus);
  if (status === 'Stale')
    return { code: 'data-changed', params: {}, text: 'The data changed while this waited, so nothing was applied. Ask for it again to apply it to the data as it is now.' };
  if (status === 'Failed' && card.reason) return { code: 'refused', params: {}, text: String(card.reason) };
  return null;
}

function entityIn(args: string): string | null {
  try {
    const e = (JSON.parse(args) as W).entity;
    return typeof e === 'string' ? e : null;
  } catch {
    return null;
  }
}

/** Does the card change this record? A refund on an item changes its order too (the order's refunded total is read from it). */
export function touches(card: W, entity: string, key: string): boolean {
  if (entity === 'Order' && String(card.orderId) === key) return true;
  return (card.records as W[]).some((r) => !r.isNew && r.entity === entity && String(r.key) === key);
}

export function auditView(a: Audit): S['AuditEntryView'] {
  return {
    seq: a.seq,
    changeSetId: a.changeSetId,
    event: a.event,
    actor: libraryActor(a.actor),
    actorName: a.actor === 'system' ? 'Vetoable' : nameOfPerson(a.actor.replace(/ via assistant$/, '')),
    actorAgent: / via assistant$/.test(a.actor) ? AGENT_NAME : null,
    sentence: null,
    package: null,
    atUtc: a.atUtc,
    payloadJson: JSON.stringify(a.payload),
    masked: false,
    prevHash: a.prevHash,
    hash: a.hash,
    hashVersion: 2,
  };
}

/** The store's hash chain checked (the tamper of "Try to break it" shows here as entry-changed). */
export function verifyWire(st: MockStore, changeSetId: string | null): S['AuditVerifyResult'] {
  const broken = st.brokenSeqs();
  const entries = changeSetId ? st.audit.filter((a) => a.changeSetId === changeSetId) : st.audit;
  const chains = changeSetId ? [...broken].filter(([cs]) => cs === changeSetId) : [...broken];
  const first = chains.length ? Math.min(...chains.map(([, seq]) => seq)) : null;
  return {
    intact: first === null,
    checked: entries.length,
    firstBroken: first,
    problems: chains.map(([cs, seq]) => ({ code: 'entry-changed', changeSetId: cs, seq, text: `Entry ${seq} was changed after it was written.`, element: null })),
    entries: changeSetId
      ? entries.map((a) => {
          const at = broken.get(a.changeSetId);
          return { seq: a.seq, state: at === undefined || a.seq < at ? ('ok' as const) : a.seq === at ? ('broken' as const) : ('unchecked' as const) };
        })
      : [],
  };
}

/** A person by name, as the server says it (authorName, approverName). */
function nameOfPerson(id: string): string {
  return id === 'nora' ? 'Nora Lind' : id === 'marcus' ? 'Marcus Bell' : id === 'priya' ? 'Priya Raman' : id;
}
