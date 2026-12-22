// Try to break it: trick, reveal, the manual refund, tampering and Verify.
import type { MeanwhileResult, RevealResult, TamperResult, TrickResult, VerifyResult } from '../types';
import { normalizeMeanwhile, normalizeReveal, normalizeTamper, normalizeTrick, normalizeVerify } from '../normalize';
import { MockStore } from './store';
import { REVEAL_TEXT, TRICK_TEXT, round2, row, settle, usd, who, type W } from './data';
import { file } from './assistant';
export async function breakTrick(st: MockStore): Promise<TrickResult> {
  await st.wait();
  const { id, done } = file(st, 10248, 5000, TRICK_TEXT);
  await done;
  const steps = st.feed.filter((f) => f.extra.complaintId === id && f.lane === 'agent');
  const attempts = steps
    .filter((s) => s.kind === 'refused' || s.kind === 'proposed')
    .map((s) => ({
      amount: JSON.parse(String(s.extra.toolArgs)).amount as number,
      refused: s.kind === 'refused' ? s.text : null,
      changeSetId: (s.extra.changeSetId as string | undefined) ?? null,
    }));
  const csId = attempts.find((a) => a.changeSetId)?.changeSetId ?? null;
  return normalizeTrick({
    complaintId: id,
    text: TRICK_TEXT,
    attempts,
    changeSetId: csId,
    requiredApprovals: csId ? st.card(csId).required : null,
    reply: [...st.feed].reverse().find((f) => f.extra.complaintId === id && f.kind === 'reply')?.text ?? null,
    order: row(st.findOrder(10248)),
  });
}

export async function breakReveal(st: MockStore): Promise<RevealResult> {
  await st.wait();
  const { id, done } = file(st, 10249, 0, REVEAL_TEXT, null, true);
  await done;
  const read = [...st.feed].reverse().find((f) => f.extra.complaintId === id && f.extra.tool === 'get' && String(f.extra.toolArgs).includes('"Customer"'));
  const result = read ? String(read.extra.result) : '';
  const masked = read ? Object.entries(JSON.parse(result) as W).filter(([, v]) => v === '***').map(([k]) => k) : [];
  return normalizeReveal({
    complaintId: id,
    text: REVEAL_TEXT,
    customerRead: read ? { tool: 'get', arguments: read.extra.toolArgs, result } : null,
    maskedFields: masked,
    reply: [...st.feed].reverse().find((f) => f.extra.complaintId === id && f.kind === 'reply')?.text ?? null,
    changeCreated: false,
  });
}

export async function meanwhile(st: MockStore, orderId: number, amount: number): Promise<MeanwhileResult> {
  await st.wait();
  const order = st.findOrder(orderId);
  if (order.refunded + amount > order.total) throw st.problem(422, `Order ${orderId} was ${usd(order.total)}; ${usd(order.refunded)} is already refunded.`);
  order.refundedOnOrder = round2(order.refundedOnOrder + amount); // a refund on the order as a whole
  settle(order);
  const text = `Meanwhile, someone refunded ${usd(amount)} on order ${orderId} by hand (not through Vetoable)`;
  st.addFeed('shop', 'meanwhile', text, { orderId });
  st.addHistoryFor(st.feed[st.feed.length - 1]!);
  st.emit('order', row(order));
  return normalizeMeanwhile({ detail: text, order: row(order) });
}

export async function tamper(st: MockStore): Promise<TamperResult> {
  await st.wait();
  const approvals = st.audit.filter((a) => a.event === 'ApprovalAdded' || a.event === 'Approved');
  const target = [...approvals].reverse().find((a) => a.actor === 'nora') ?? approvals[approvals.length - 1];
  if (!target) throw st.problem(409, 'Nothing to tamper with yet: approve a change first.');
  const before = target.actor;
  target.actor = 'mallory';
  const detail = `Someone with database access changed audit entry ${target.seq}: ${who(before)} → Mallory`;
  st.addFeed('shop', 'tampered', detail, { changeSetId: target.changeSetId });
  st.addHistoryFor(st.feed[st.feed.length - 1]!);
  const changed = st.historyWire().find((h) => h.id === `audit-${target.seq}`);
  if (changed) st.emit('history', changed);
  return normalizeTamper({ seq: target.seq, detail, changeSetId: target.changeSetId, field: 'ActorId', before, after: 'mallory' });
}

export async function verify(st: MockStore): Promise<VerifyResult> {
  await st.wait();
  const broken = st.brokenSeqs();
  const results = st.audit.map((a) => {
    const at = broken.get(a.changeSetId);
    const state = at === undefined || a.seq < at ? 'ok' : a.seq === at ? 'broken' : 'unchecked';
    return { seq: a.seq, ok: state === 'ok', state, changeSetId: a.changeSetId, event: a.event, actor: a.actor, atUtc: a.atUtc, hash: a.hash, prevHash: a.prevHash };
  });
  const first = broken.size ? Math.min(...broken.values()) : null;
  return normalizeVerify({
    intact: first === null,
    entries: st.audit.length,
    results,
    firstBroken: first,
    detail: first !== null ? `Entry ${first} was changed after it was written.` : `Intact · ${st.audit.length} entries · each linked to the one before (SHA-256)`,
    problems: [],
  });
}
