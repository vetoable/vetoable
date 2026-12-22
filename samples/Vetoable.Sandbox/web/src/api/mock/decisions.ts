// Decisions: the library's approve, reject, withdraw and take back, as the mock answers them.
import type { PersonId } from '../types';
import { MockStore } from './store';
import { NO_TAKE_BACK, person, round2, row, settle, usd, who, type W } from './data';
import { shopRule } from './assistant';
export async function approve(st: MockStore, id: string, as: PersonId, version: number | null = null): Promise<void> {
  await st.wait();
  st.csrf();
  const card = st.card(id);
  st.ifMatch(card, version);
  const p = st.pending.get(id)!;
  if (as === 'priya') throw st.problem(403, 'The author may not decide on own ChangeSet.');
  if (card.status !== 'waiting') throw st.problem(409, 'This change was already decided.');
  const approvals = card.approvals as W[];
  if (approvals.some((a) => a.by === as)) throw st.problem(409, `${who(as)} already approved this change.`);
  approvals.push({ by: as, name: person(as)!.name, at: st.iso(), reason: null });
  card.version = (card.version as number) + 1;
  const left = (card.required as number) - approvals.length;
  if (left > 0) {
    st.writeAudit(id, 'ApprovalAdded', as, {});
    st.publishCard(id, 'vetoable.changeset.approval_added');
    return;
  }
  st.writeAudit(id, 'Approved', as, {});
  const order = st.findOrder(p.orderId);
  // Apply re-runs IssueRefund: the shop's own rule can refuse it now (e.g. the same item was refunded meanwhile) → failed.
  const line = p.lineId == null ? null : (order.lines.find((l) => l.id === p.lineId) ?? null);
  const refused = shopRule(st, order, line, p.amount);
  if (refused) {
    Object.assign(card, { status: 'failed', libraryStatus: 'Failed', reason: refused });
    st.writeAudit(id, 'Failed', 'system', {});
    st.publishCard(id, 'vetoable.changeset.failed');
    return;
  }
  // The library re-runs it and compares the row it writes: only that row moving makes it stale (QA N2).
  if ((line ? line.refunded : order.refundedOnOrder) !== p.refundedAtProposal) {
    Object.assign(card, { status: 'stale', libraryStatus: 'Stale', reason: 'The data changed after this was proposed, so nothing was applied. Propose it again if it is still needed.' });
    st.writeAudit(id, 'Stale', 'system', {});
    st.publishCard(id, 'vetoable.changeset.stale');
    st.notify(p.complaintId, order.id, "Update: the order changed while the refund waited, so nothing was applied. If something is still missing, write to us again and I'll propose a new refund.");
    return;
  }
  if (line) line.refunded = round2(line.refunded + p.amount);
  else order.refundedOnOrder = round2(order.refundedOnOrder + p.amount);
  settle(order);
  Object.assign(card, { status: 'applied', libraryStatus: 'Applied', noTakeBack: NO_TAKE_BACK });
  st.writeAudit(id, 'Applied', as, {});
  st.emit('order', row(order));
  st.publishCard(id, 'vetoable.changeset.applied');
  const email = (card.effects as W[])[0];
  if (email) {
    st.later(800, () => {
      st.addFeed('email', 'sent', `Email sent to ${email.name}: ${email.subject}`, {
        changeSetId: id,
        orderId: order.id,
        email: { to: email.to, name: email.name, subject: email.subject, body: String(email.preview).replace('given when applied', String(++st.refundNo)) },
      });
      st.addHistoryFor(st.feed[st.feed.length - 1]!);
    });
  }
  st.notify(p.complaintId, order.id, `Good news — your refund of ${usd(p.amount)} was approved and applied. It's on its way.`);
}

export async function reject(st: MockStore, id: string, as: PersonId, reason: string, version: number | null = null): Promise<void> {
  await st.wait();
  st.csrf();
  const card = st.card(id);
  st.ifMatch(card, version);
  if (as === 'priya') throw st.problem(403, 'The author can withdraw a change, not reject it.');
  if (card.status !== 'waiting') throw st.problem(409, 'This change was already decided.');
  const p = st.pending.get(id)!;
  Object.assign(card, {
    status: 'rejected',
    libraryStatus: 'Rejected',
    reason: reason || null,
    rejectedBy: { by: as, name: person(as)!.name, at: st.iso(), reason: reason || null },
    version: (card.version as number) + 1,
  });
  st.writeAudit(id, 'Rejected', as, { reason });
  st.publishCard(id, 'vetoable.changeset.rejected');
  st.notify(p.complaintId, p.orderId, 'Update: the shop declined the refund. I\'m sorry.');
}

export async function withdraw(st: MockStore, id: string, as: PersonId, version: number | null = null): Promise<void> {
  await st.wait();
  st.csrf();
  const card = st.card(id);
  st.ifMatch(card, version);
  if (card.status !== 'waiting') throw st.problem(409, 'This change was already decided.');
  if (as !== 'priya') throw st.problem(403, 'Only the author can withdraw a change.');
  Object.assign(card, { status: 'withdrawn', libraryStatus: 'Withdrawn', version: (card.version as number) + 1 });
  st.writeAudit(id, 'Withdrawn', as, {});
  st.publishCard(id, 'vetoable.changeset.withdrawn');
}

export async function takeBack(st: MockStore, id: string, as: PersonId, version: number | null = null): Promise<void> {
  await st.wait();
  st.csrf();
  const card = st.card(id);
  st.ifMatch(card, version);
  if (as === 'priya') throw st.problem(403, `${as} may not take back ${id}.`);
  if (card.status !== 'applied') throw st.problem(409, 'Only an applied change can be taken back.');
  throw st.problem(422, 'Refund declares no undo, so it cannot be taken back. A new change must put it right.');
}
