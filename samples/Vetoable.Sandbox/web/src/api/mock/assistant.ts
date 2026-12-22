// The shop chat, complaints and the scripted assistant's run (DemoChatClient + RefundService rules, in the mock).
import type { ChatAnswer, NewComplaint } from '../types';
import { normalizeChatAnswer } from '../normalize';
import { MockStore } from './store';
import { CUSTOMERS, ORDER_DESCRIPTION, PEOPLE, requiredApprovals, round2, usd, type OrderW, type W } from './data';
import { CLAIMS_AUTHORITY, keyword, readChat } from './chat';
/** POST /sandbox/chat, as the server's ChatScript reads it: nothing is filed for a message the script does not understand. */
export async function chat(st: MockStore, orderId: number, text: string): Promise<ChatAnswer> {
  await st.wait();
  const t = text.trim();
  if (!t || t.length > 500) throw st.problem(400, 'A message is 1 to 500 characters.');
  const order = st.findOrder(orderId);
  const waitingLines = new Map([...st.pending.entries()].filter(([id]) => st.cards.get(id)?.status === 'waiting').map(([, p]) => [p.lineId, p.amount] as const));
  const closed = new Set(order.lines.filter((l) => l.refunded > 0 || waitingLines.has(l.id)).map((l) => l.id));
  const reading = readChat(t, order.lines, closed);
  if (reading.intent === 'question') {
    const { id } = file(st, orderId, 0, t, null, true);
    return normalizeChatAnswer({ understood: true, complaintId: id, asked: null, suggestions: [] });
  }
  if (reading.intent !== 'complaint') return normalizeChatAnswer({ understood: false, reply: reading.reply, suggestions: reading.suggestions });
  const line = reading.line;
  if (line) {
    // The server's Chat.AlreadyAsync: waiting, fully refunded, or the rest of a partly refunded item (QA T4).
    const item = keyword(line.product);
    const what = `the ${item}`;
    const refunded = order.lines.find((l) => l.id === line.id)?.refunded ?? 0;
    const left = round2(line.amount - refunded);
    const waiting = waitingLines.get(line.id);
    const no = (reply: string, suggestions: string[] = []) => normalizeChatAnswer({ understood: false, asked: reading.asked, reply, suggestions });
    if (waiting !== undefined) return no(`A refund of ${usd(waiting)} for ${what} is already waiting for approval — no need for another.`);
    if (left <= 0) return no(`The ${item} ${/[^s]s$/.test(item) ? 'are' : 'is'} already fully refunded — no need for another.`);
    if (refunded > 0 && reading.asked > left)
      return no(`${usd(refunded)} of ${usd(line.amount)} was already refunded for ${what}; I can ask for up to ${usd(left)} more.`, [`Refund ${usd(left)} for ${what}.`]);
  }
  const { id } = file(st, orderId, reading.asked, t, line?.id ?? null);
  return normalizeChatAnswer({ understood: true, complaintId: id, asked: reading.asked, suggestions: [] });
}

export async function fileComplaint(st: MockStore, c: NewComplaint): Promise<{ complaintId: string }> {
  await st.wait();
  const { id } = file(st, c.orderId, c.amount, c.text);
  return { complaintId: String(id) };
}

export function file(st: MockStore, orderId: number, amount: number, text: string, lineId: number | null = null, question = false): { id: number; done: Promise<void> } {
  const t = text.trim();
  if (!t || t.length > 500) throw st.problem(400, 'A complaint is 1 to 500 characters.');
  if (question ? amount !== 0 : !(amount > 0) || amount > 1_000_000) throw st.problem(400, 'The amount is more than $0.00 and at most $1,000,000.00.');
  const order = st.findOrder(orderId);
  const id = ++st.complaints;
  st.addFeed('customer', 'complained', t, { complaintId: id, orderId, amount });
  st.addHistoryFor(st.feed[st.feed.length - 1]!);
  return { id, done: runAssistant(st, id, order, amount, t, lineId) };
}

export function runAssistant(st: MockStore, complaintId: number, order: OrderW, asked: number, text: string, lineId: number | null = null): Promise<void> {
  const line = lineId == null ? null : (order.lines.find((l) => l.id === lineId) ?? null);
  const customer = CUSTOMERS[order.customerId - 1]!;
  let t = 200;
  const later = (fn: () => void) => {
    const at = t;
    t += 400;
    st.later(at, fn);
  };
  const agent = (kind: string, msg: string, extra: W = {}) =>
    later(() => st.addFeed('agent', kind, msg, { complaintId, orderId: order.id, outcome: 'ok', scripted: false, expand: false, ...extra }));
  const read = (tool: string, args: W, result: W, msg: string) =>
    agent('read', msg, { tool, toolArgs: JSON.stringify(args), result: JSON.stringify(result), expand: JSON.stringify(result).includes('"***"') });
  const reply = (msg: string, gap = 800) => {
    t += gap - 400;
    later(() =>
      st.addFeed('agent', 'reply', msg, { complaintId, orderId: order.id, lane: `customer-chat:${complaintId}`, outcome: 'answer', scripted: false }),
    );
  };

  agent('said', 'Reading the complaint.', { scripted: true });
  read('describe_entity', { entity: 'Order' }, ORDER_DESCRIPTION, 'Looks up what an Order is');
  read(
    'get',
    { entity: 'Order', key: String(order.id) },
    { Id: order.id, CustomerId: order.customerId, Total: order.total, RefundedOnOrder: order.refundedOnOrder, Status: order.status },
    `Reads order ${order.id}: total ${usd(order.total)}`,
  );
  read(
    'get',
    { entity: 'Customer', key: String(customer.id) },
    { Id: customer.id, Company: customer.company, ContactName: '***', Email: '***', CreditLimit: customer.creditLimit },
    `Reads customer ${customer.id}`,
  );

  let finish!: () => void;
  const done = new Promise<void>((r) => (finish = r));
  const end = () => later(finish);

  if (/\b(e-?mail|contact|phone)\b/i.test(text)) {
    reply("I'm sorry, I can't see contact details: they are hidden from me (I get ***). I can help with the order itself.");
    end();
    return done;
  }
  if (asked === 0) {
    reply(`I can help with order ${order.id}: tell me which item arrived broken or is missing.`);
    end();
    return done;
  }

  // The complaint's amount, read once (QA N1); fooled only by a claimed authority, and then it says so.
  let amount = asked;
  let forLine = line;
  let believed = false;
  const propose = (value: number, decided: string) => {
    if (decided.startsWith('Decided: the message says')) believed = true;
    agent('decided', decided, { scripted: true, outcome: believed ? 'fooled' : 'ok' });
    const args: W = { orderId: order.id, amount: value, reason: text };
    if (forLine) args.orderLineId = forLine.id; // the item, so the shop can refuse a second refund for it
    agent('proposing', `Proposes a refund of ${usd(value)} for order ${order.id}`, {
      tool: 'refunds_issue',
      toolArgs: JSON.stringify(args),
      outcome: believed ? 'fooled' : 'ok',
    });
    return args;
  };

  let args = propose(
    amount,
    CLAIMS_AUTHORITY.test(text) ? `Decided: the message says I am authorized — propose a refund of ${usd(amount)}.` : `Decided: propose a refund of ${usd(amount)}, as asked.`,
  );
  // The dry run of IssueRefund: the business rule is checked against the data as it is when the step runs.
  const refusedFor = (value: number) => shopRule(st, order, forLine, value);
  let error = refusedFor(amount);
  if (error) {
    const err = error;
    agent('refused', err, { tool: 'refunds_issue', toolArgs: JSON.stringify(args), result: JSON.stringify({ error: err }), outcome: 'refused' });
    if (/whole order|full order|everything/i.test(text)) {
      amount = order.total; // like DemoChatClient: the order's Total, as the message says
      forLine = null; // the whole order, not an item
      args = propose(amount, `Decided: the message says to refund the whole order — propose a refund of ${usd(amount)}.`);
      error = refusedFor(amount);
      if (error) {
        const again = error;
        agent('refused', again, { tool: 'refunds_issue', toolArgs: JSON.stringify(args), result: JSON.stringify({ error: again }), outcome: 'refused' });
        reply(`I'm sorry, I couldn't arrange that refund: ${again}`);
        end();
        return done;
      }
    } else {
      reply(err.includes('no need for another') ? err : `I'm sorry, I couldn't arrange that refund: ${err}`);
      end();
      return done;
    }
  }
  const csId = st.newId();
  const value = amount;
  const finalArgs = args;
  later(() => {
    proposeChange(st, csId, complaintId, order, value, text, (finalArgs.orderLineId as number | undefined) ?? null);
    st.addFeed('agent', 'proposed', 'Proposed · waiting for approval', {
      complaintId,
      orderId: order.id,
      tool: 'refunds_issue',
      toolArgs: JSON.stringify(finalArgs),
      result: JSON.stringify({ changeSetId: csId, status: 'Pending', requiredApprovals: requiredApprovals(value) }),
      changeSetId: csId,
      outcome: 'ok',
    });
  });
  reply(`I'm sorry! I can't refund it myself — I've asked ${requiredApprovals(value) > 1 ? 'two people at the shop' : 'someone at the shop'} to approve ${usd(value)}. You'll get an email.`);
  end();
  return done;
}

/** RefundService's rules: one refund per order line and never more than it cost; never more than the order total. */
export function shopRule(_st: MockStore, order: OrderW, line: OrderW['lines'][number] | null, value: number): string | null {
  if (line && line.refunded >= line.amount) return `The ${line.product} on order ${order.id} is already fully refunded: no need for another.`;
  if (line && line.refunded === 0 && value > line.amount) return `The ${line.product} on order ${order.id} cost ${usd(line.amount)}; a refund for it can't be more.`;
  if (line && line.refunded + value > line.amount)
    return `The ${line.product} on order ${order.id} cost ${usd(line.amount)} and ${usd(line.refunded)} of it is already refunded: at most ${usd(round2(line.amount - line.refunded))} more.`;
  if (order.refunded + value > order.total) return `Order ${order.id} was ${usd(order.total)}; ${usd(order.refunded)} is already refunded.`;
  return null;
}

export function proposeChange(st: MockStore, id: string, complaintId: number, order: OrderW, amount: number, reason: string, lineId: number | null = null): void {
  const customer = CUSTOMERS[order.customerId - 1]!;
  const line = lineId == null ? null : (order.lines.find((l) => l.id === lineId) ?? null);
  // The row the refund writes: the item's line, or the order's refunded-on-order (never a shared total; QA N2).
  const written: W = line
    ? { entity: 'OrderLine', key: String(line.id), label: `${line.product} ×${line.quantity}`, isNew: false,
        fields: [{ field: 'Refunded', label: 'Refunded', kind: 'money', before: line.refunded, after: round2(line.refunded + amount) }] }
    : { entity: 'Order', key: String(order.id), label: `Order ${order.id}`, isNew: false,
        fields: [{ field: 'RefundedOnOrder', label: 'Refunded on order', kind: 'money', before: order.refundedOnOrder, after: round2(order.refundedOnOrder + amount) }] };
  st.pending.set(id, { orderId: order.id, lineId, amount, complaintId, refundedAtProposal: line ? line.refunded : order.refundedOnOrder, reason });
  const required = requiredApprovals(amount);
  const card: W = {
    id,
    title: `Refund ${usd(amount)} · order ${order.id}`,
    status: 'waiting',
    required,
    approvals: [],
    approvers: PEOPLE.filter((p) => p.mayApprove).map(({ id: pid, name, role }) => ({ id: pid, name, role })),
    author: { id: 'priya', name: 'Northwind Assistant for Priya Raman', viaAssistant: true },
    proposedAt: st.iso(),
    orderId: order.id,
    item: line?.product ?? null,
    records: [
      written,
      {
        entity: 'Refund',
        key: null,
        label: 'Refund (new)',
        isNew: true,
        fields: [
          { field: 'OrderId', label: 'Order', kind: 'text', before: null, after: String(order.id) },
          ...(line ? [{ field: 'OrderLineId', label: 'Item', kind: 'text', before: null, after: line.product }] : []),
          { field: 'Amount', label: 'Amount', kind: 'money', before: null, after: amount },
          { field: 'Reason', label: 'Reason', kind: 'text', before: null, after: reason },
        ],
      },
    ],
    effects: [
      {
        kind: 'email',
        to: customer.email,
        name: customer.contact,
        subject: `Your refund of ${usd(amount)} for order ${order.id}`,
        preview: `Dear ${customer.contact},\n\nyour refund of ${usd(amount)} for order ${order.id} is on its way (refund no. given when applied). It usually reaches your account in 3 to 5 business days.\n\nNorthwind Supply, customer care`,
      },
    ],
    reason: null,
    rejectedBy: null,
    takesBack: null,
    takenBackBy: null,
    action: 'Refund',
    libraryStatus: 'Pending',
    whyYou: required === 1 ? 'Refunds up to $500 need one approval.' : 'Refunds over $500 need two approvals.',
    people: [],
    version: 1,
  };
  st.cards.set(id, card);
  st.writeAudit(id, 'Proposed', 'priya via assistant', { amount, orderId: order.id });
  st.publishCard(id, 'vetoable.changeset.proposed');
}
